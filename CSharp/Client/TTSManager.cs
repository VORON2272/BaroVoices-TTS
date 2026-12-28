using System;
using System.IO;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Collections.Concurrent;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.LuaCs;
using Barotrauma.Networking;
using Barotrauma.Sounds;
using MoonSharp.Interpreter;
using HarmonyLib;
using Microsoft.Xna.Framework;
using System.Reflection;
using System.Collections.Generic;

public class TTSModPlugin : IAssemblyPlugin
{
    public void Initialize()
    {
        try 
        {
            UserData.RegisterType(typeof(TTSManager));
            if (LuaCsSetup.Instance?.Lua != null)
            {
                LuaCsSetup.Instance.Lua.Globals["TTSManager"] = typeof(TTSManager);
            }
            TTSManager.Initialize();
        }
        catch (Exception e)
        {
            TTSManager.Log("[BaroVoices TTS] Error initializing C# plugin: " + e.Message);
        }
    }
    
    private Harmony harmony;

    public void OnLoadCompleted() {}
    public void PreInitPatching() 
    {
        try 
        {
            harmony = new Harmony("ttsmod.ui");
            var pauseMethod = typeof(GUI).GetMethod("TogglePauseMenu", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            if (pauseMethod != null)
            {
                harmony.Patch(
                    original: pauseMethod,
                    postfix: new HarmonyMethod(typeof(TTSModMenu).GetMethod("OnTogglePauseMenu", BindingFlags.Public | BindingFlags.Static))
                );
            }
            else
            {
                TTSManager.HarmonyPatchError = "GUI.TogglePauseMenu not found";
            }

            var applyDistMethod = typeof(ChatMessage).GetMethod(
                "ApplyDistanceEffect",
                BindingFlags.Public | BindingFlags.Static,
                null,
                new Type[] { typeof(string), typeof(ChatMessageType), typeof(Character), typeof(Character) },
                null
            );
            if (applyDistMethod != null)
            {
                harmony.Patch(
                    original: applyDistMethod,
                    prefix: new HarmonyMethod(typeof(TTSManager).GetMethod("OnApplyDistanceEffectPrefix", BindingFlags.Public | BindingFlags.Static))
                );
            }
            else
            {
                TTSManager.HarmonyPatchError = (TTSManager.HarmonyPatchError ?? "") + " ChatMessage.ApplyDistanceEffect not found";
            }
        }
        catch (Exception e)
        {
            TTSManager.HarmonyPatchError = e.Message;
            TTSManager.WriteLog("ERROR", "[BaroVoices TTS] Harmony PreInitPatching failed: " + e);
        }
    }
    
    public void Dispose() 
    {
        harmony?.UnpatchSelf();
        TTSModMenu.CloseMenu();
        TTSModMenu.DisposeAssets();
        TTSManager.Shutdown();
    }
}

public class TTSSettings
{
    public int GlobalVolume = 100;
    public int VolumeBoost = 100;
    public int BaseRate = 0;
    public bool EnableUniqueVoices = true;
    public int MyPitch = 0;
    public int MySpeed = 0;
    public string VoiceName = "";
    public string TTSEngine = "silero";
    public bool DebugLogging = false;
    public bool EnableBotTTS = true;
    public int SampleRate = 24000;
    public bool EnableVoiceQueue = true;
    public bool EnableSuitMuffle = true;
    public bool EnableRoomMuffle = true;
    public bool EnableRadioFilter = true;
    public bool ForceRadioMode = false;
    public int RadioStaticIntensity = 100;
    public int RadioEffectiveRange = 0; // 0 = Vanilla / Auto
}

public class QueuedVoiceAudio
{
    public Character Character;
    public byte[] WavBytes;
    public int Volume;
    public string MsgType;
    public float Distance;
    public float? ForcedGarble;
    public int? StaticIntensityOverride;
}

public class BotVoiceAssignment
{
    public string BotName;
    public string VoiceId;
    public string Engine = "silero";
    public int Speed = 0;
    public bool IsLocked = false;
}

public class VoiceDef
{
    public string Id;
    public string Engine; // "silero" or "piper"
    public string Lang;   // "ru", "en", "zh"
    public string Gender; // "female" or "male"
    public string NameRu;
    public string NameZh;
    public string NameEn;
    public string ModelTag;

    public string GetName()
    {
        if (TTSManager.IsRussianLanguage) return NameRu;
        if (TTSManager.IsChineseLanguage) return NameZh;
        return NameEn;
    }
}

public static class TTSManager
{
    public static TTSSettings Settings { get; private set; } = new TTSSettings();
    public static readonly Dictionary<string, BotVoiceAssignment> BotVoices = new Dictionary<string, BotVoiceAssignment>(StringComparer.OrdinalIgnoreCase);

    public static bool IsFemaleCharacter(Character character)
    {
        return character?.Info != null && character.Info.IsFemale;
    }

    public static List<Character> GetCrewBots()
    {
        var result = new List<Character>();
        try
        {
            if (GameMain.GameSession?.CrewManager != null)
            {
                foreach (var c in GameMain.GameSession.CrewManager.GetCharacters())
                {
                    if (c != null && c.IsBot && !c.IsDead && !result.Contains(c))
                    {
                        result.Add(c);
                    }
                }
            }
            if (result.Count == 0 && Character.CharacterList != null)
            {
                foreach (var c in Character.CharacterList)
                {
                    if (c != null && c.IsBot && !c.IsDead)
                    {
                        if (Character.Controlled != null && c.TeamID == Character.Controlled.TeamID)
                        {
                            if (!result.Contains(c)) result.Add(c);
                        }
                        else if (c.TeamID == CharacterTeamType.Team1)
                        {
                            if (!result.Contains(c)) result.Add(c);
                        }
                    }
                }
            }
        }
        catch { }
        return result;
    }

    public static readonly List<VoiceDef> AvailableVoiceDefs = new List<VoiceDef>
    {
        // Russian - Silero
        new VoiceDef { Id = "baya", Engine = "silero", Lang = "ru", Gender = "female", NameRu = "Байя", NameZh = "Baya", NameEn = "Baya", ModelTag = "Silero v4" },
        new VoiceDef { Id = "aidar", Engine = "silero", Lang = "ru", Gender = "male", NameRu = "Айдар", NameZh = "Aidar", NameEn = "Aidar", ModelTag = "Silero v4" },
        new VoiceDef { Id = "kseniya", Engine = "silero", Lang = "ru", Gender = "female", NameRu = "Ксения", NameZh = "Kseniya", NameEn = "Kseniya", ModelTag = "Silero v4" },
        new VoiceDef { Id = "xenia", Engine = "silero", Lang = "ru", Gender = "female", NameRu = "Ксения v2", NameZh = "Xenia v2", NameEn = "Xenia v2", ModelTag = "Silero v4" },
        new VoiceDef { Id = "eugene", Engine = "silero", Lang = "ru", Gender = "male", NameRu = "Евгений", NameZh = "Eugene", NameEn = "Eugene", ModelTag = "Silero v4" },

        // Russian - Piper
        new VoiceDef { Id = "baya", Engine = "piper", Lang = "ru", Gender = "female", NameRu = "Ирина", NameZh = "Irina", NameEn = "Irina", ModelTag = "Piper ONNX" },
        new VoiceDef { Id = "aidar", Engine = "piper", Lang = "ru", Gender = "male", NameRu = "Дмитрий", NameZh = "Dmitri", NameEn = "Dmitri", ModelTag = "Piper ONNX" },
        new VoiceDef { Id = "kseniya", Engine = "piper", Lang = "ru", Gender = "male", NameRu = "Денис", NameZh = "Denis", NameEn = "Denis", ModelTag = "Piper ONNX" },
        new VoiceDef { Id = "xenia", Engine = "piper", Lang = "ru", Gender = "male", NameRu = "Руслан", NameZh = "Ruslan", NameEn = "Ruslan", ModelTag = "Piper ONNX" },

        // English - Silero
        new VoiceDef { Id = "en_0", Engine = "silero", Lang = "en", Gender = "female", NameRu = "En 0", NameZh = "En 0", NameEn = "En 0", ModelTag = "Silero v3" },
        new VoiceDef { Id = "en_13", Engine = "silero", Lang = "en", Gender = "male", NameRu = "En 13", NameZh = "En 13", NameEn = "En 13", ModelTag = "Silero v3" },
        new VoiceDef { Id = "en_15", Engine = "silero", Lang = "en", Gender = "male", NameRu = "En 15", NameZh = "En 15", NameEn = "En 15", ModelTag = "Silero v3" },
        new VoiceDef { Id = "en_22", Engine = "silero", Lang = "en", Gender = "male", NameRu = "En 22", NameZh = "En 22", NameEn = "En 22", ModelTag = "Silero v3" },

        // English - Piper Arctic
        new VoiceDef { Id = "en_0", Engine = "piper", Lang = "en", Gender = "female", NameRu = "Arctic 0", NameZh = "Arctic 0", NameEn = "Arctic 0", ModelTag = "Piper Arctic" },
        new VoiceDef { Id = "en_1", Engine = "piper", Lang = "en", Gender = "male", NameRu = "Arctic 1", NameZh = "Arctic 1", NameEn = "Arctic 1", ModelTag = "Piper Arctic" },
        new VoiceDef { Id = "en_2", Engine = "piper", Lang = "en", Gender = "female", NameRu = "Arctic 2", NameZh = "Arctic 2", NameEn = "Arctic 2", ModelTag = "Piper Arctic" },
        new VoiceDef { Id = "en_4", Engine = "piper", Lang = "en", Gender = "female", NameRu = "Arctic 4", NameZh = "Arctic 4", NameEn = "Arctic 4", ModelTag = "Piper Arctic" },
        new VoiceDef { Id = "en_5", Engine = "piper", Lang = "en", Gender = "female", NameRu = "Arctic 5", NameZh = "Arctic 5", NameEn = "Arctic 5", ModelTag = "Piper Arctic" },
        new VoiceDef { Id = "en_6", Engine = "piper", Lang = "en", Gender = "male", NameRu = "Arctic 6", NameZh = "Arctic 6", NameEn = "Arctic 6", ModelTag = "Piper Arctic" },
        new VoiceDef { Id = "en_7", Engine = "piper", Lang = "en", Gender = "male", NameRu = "Arctic 7", NameZh = "Arctic 7", NameEn = "Arctic 7", ModelTag = "Piper Arctic" },

        // Chinese - Piper
        new VoiceDef { Id = "zh_huayan", Engine = "piper", Lang = "zh", Gender = "male", NameRu = "Хуаянь (华严)", NameZh = "华严 (标准普通话)", NameEn = "Huayan (Mandarin)", ModelTag = "Piper ONNX" },
        new VoiceDef { Id = "zh_huayan_officer", Engine = "piper", Lang = "zh", Gender = "male", NameRu = "Хуаянь - Офицер СБ", NameZh = "华严 (安全官/低音)", NameEn = "Huayan (Security Officer)", ModelTag = "Piper Custom" },
        new VoiceDef { Id = "zh_huayan_cadet", Engine = "piper", Lang = "zh", Gender = "male", NameRu = "Хуаянь - Матрос", NameZh = "华严 (水手/青年)", NameEn = "Huayan (Sailor Cadet)", ModelTag = "Piper Custom" },
        new VoiceDef { Id = "zh_xiao_ya", Engine = "piper", Lang = "zh", Gender = "female", NameRu = "Сяоя (晓雅)", NameZh = "晓雅 (温柔女声)", NameEn = "Xiaoya (Gentle Female)", ModelTag = "Piper ONNX" },
        new VoiceDef { Id = "zh_xiao_ya_medic", Engine = "piper", Lang = "zh", Gender = "female", NameRu = "Сяоя - Медик", NameZh = "晓雅 (医师/轻柔)", NameEn = "Xiaoya (Medic Soft)", ModelTag = "Piper Custom" },
        new VoiceDef { Id = "zh_chaowen", Engine = "piper", Lang = "zh", Gender = "female", NameRu = "Чаовэнь (超雯)", NameZh = "超雯 (沉稳女声)", NameEn = "Chaowen (Composed Female)", ModelTag = "Piper ONNX" },
        new VoiceDef { Id = "zh_chaowen_captain", Engine = "piper", Lang = "zh", Gender = "female", NameRu = "Чаовэнь - Капитан", NameZh = "超雯 (指挥官/庄重)", NameEn = "Chaowen (Captain)", ModelTag = "Piper Custom" },
        new VoiceDef { Id = "zh_chaowen_engineer", Engine = "piper", Lang = "zh", Gender = "female", NameRu = "Чаовэнь - Инженер", NameZh = "超雯 (技师/明朗)", NameEn = "Chaowen (Engineer)", ModelTag = "Piper Custom" },
    };

    private static readonly System.Net.Http.HttpClient httpClient = CreateHttpClient();

    private static System.Net.Http.HttpClient CreateHttpClient()
    {
        try
        {
            var handler = new System.Net.Http.HttpClientHandler
            {
                UseProxy = false,
                Proxy = null,
                AutomaticDecompression = System.Net.DecompressionMethods.None
            };
            return new System.Net.Http.HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(60)
            };
        }
        catch
        {
            return new System.Net.Http.HttpClient
            {
                Timeout = TimeSpan.FromSeconds(60)
            };
        }
    }

    private static readonly ConcurrentDictionary<Character, ConcurrentQueue<QueuedVoiceAudio>> characterVoiceQueues = new ConcurrentDictionary<Character, ConcurrentQueue<QueuedVoiceAudio>>();
    private static readonly ConcurrentQueue<QueuedVoiceAudio> globalVoiceQueue = new ConcurrentQueue<QueuedVoiceAudio>();

    public static int GlobalVolume 
    { 
        get => Settings.GlobalVolume; 
        set { Settings.GlobalVolume = value; SaveSettings(); }
    }
    public static int VolumeBoost 
    { 
        get => Settings.VolumeBoost; 
        set { Settings.VolumeBoost = value; SaveSettings(); }
    }
    public static int BaseRate 
    { 
        get => Settings.BaseRate; 
        set { Settings.BaseRate = value; SaveSettings(); }
    }
    public static bool EnableUniqueVoices 
    { 
        get => Settings.EnableUniqueVoices; 
        set { Settings.EnableUniqueVoices = value; SaveSettings(); }
    }
    public static int MyPitch 
    { 
        get => Settings.MyPitch; 
        set { Settings.MyPitch = value; SaveSettings(); }
    }
    public static int MySpeed 
    { 
        get => Settings.MySpeed; 
        set { Settings.MySpeed = value; SaveSettings(); }
    }
    public static string VoiceName 
    { 
        get => Settings.VoiceName; 
        set { Settings.VoiceName = value; SaveSettings(); }
    }
    public static string TTSEngine 
    { 
        get => Settings.TTSEngine; 
        set { Settings.TTSEngine = value; SaveSettings(); }
    }
    public static bool DebugLogging 
    { 
        get => Settings.DebugLogging; 
        set { Settings.DebugLogging = value; SaveSettings(); }
    }
    public static bool EnableBotTTS 
    { 
        get => Settings.EnableBotTTS; 
        set { Settings.EnableBotTTS = value; SaveSettings(); }
    }
    public static int SampleRate 
    { 
        get => Settings.SampleRate; 
        set { Settings.SampleRate = value; SaveSettings(); }
    }
    public static bool EnableVoiceQueue 
    { 
        get => Settings.EnableVoiceQueue; 
        set { Settings.EnableVoiceQueue = value; SaveSettings(); }
    }
    public static bool EnableSuitMuffle 
    { 
        get => Settings.EnableSuitMuffle; 
        set { Settings.EnableSuitMuffle = value; SaveSettings(); }
    }
    public static bool EnableRoomMuffle 
    { 
        get => Settings.EnableRoomMuffle; 
        set { Settings.EnableRoomMuffle = value; SaveSettings(); }
    }
    public static bool EnableRadioFilter 
    { 
        get => Settings.EnableRadioFilter; 
        set { Settings.EnableRadioFilter = value; SaveSettings(); }
    }
    public static bool ForceRadioMode
    {
        get => Settings.ForceRadioMode;
        set { Settings.ForceRadioMode = value; SaveSettings(); }
    }
    public static int RadioStaticIntensity
    {
        get => Settings.RadioStaticIntensity;
        set { Settings.RadioStaticIntensity = Math.Max(0, Math.Min(200, value)); SaveSettings(); }
    }
    public static int RadioEffectiveRange
    {
        get => Settings.RadioEffectiveRange;
        set { Settings.RadioEffectiveRange = Math.Max(0, Math.Min(15000, value)); SaveSettings(); }
    }

    private sealed class DynamicVoiceSound : Sound
    {
        private readonly short[] pcmSamples;
        private readonly double durationSeconds;
        private int sampleCursor = 0;

        private readonly HighpassFilter radioHp;
        private readonly LowpassFilter radioLp;
        private readonly LowpassFilter muffleLp;
        private readonly LowpassFilter narrowLp;
        private readonly HighpassFilter staticHp;

        private uint rngState = 0x9E3779B9u;
        private float currentDropEnv = 1f;
        private float targetDropEnv = 1f;
        private int dropSamplesRemaining = 0;
        private float currentBurstGain = 0.3f;
        private float targetBurstGain = 0.3f;
        private int burstSamplesRemaining = 0;
        private double phasePos = 0.0;
        private int holdCounter = 0;
        private float heldSample = 0f;

        public volatile float LiveGarble = 0f;
        public volatile bool LiveMuffled = false;
        public volatile float LiveStaticScale = 1f;
        public volatile bool LiveRadioFilter = false;
        public volatile float CurrentAmplitude = 0f;

        public override double? DurationSeconds => durationSeconds;

        public DynamicVoiceSound(SoundManager owner, short[] samples, int sampleRate)
            : base(owner, "BaroVoices_DynamicStream", stream: true, streamsReliably: false, xElement: null, getFullPath: false)
        {
            pcmSamples = samples ?? Array.Empty<short>();
            base.ALFormat = 4353; // AL_FORMAT_MONO16
            base.SampleRate = sampleRate > 0 ? sampleRate : 48000;
            durationSeconds = pcmSamples.Length / (double)base.SampleRate;
            rngState ^= (uint)Environment.TickCount;
            if (rngState == 0) rngState = 0x6D2B79F5u;

            radioHp = new HighpassFilter(base.SampleRate, 350.0);
            radioLp = new LowpassFilter(base.SampleRate, 4800.0);
            muffleLp = new LowpassFilter(base.SampleRate, 600.0);
            narrowLp = new LowpassFilter(base.SampleRate, 2200.0);
            staticHp = new HighpassFilter(base.SampleRate, 300.0);
        }

        private float NextRand01()
        {
            uint x = rngState;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            rngState = x;
            return (x & 0x00FFFFFFu) / 16777216f;
        }

        public override int FillStreamBuffer(int samplePos, short[] buffer)
        {
            if (buffer == null || buffer.Length == 0 || sampleCursor >= pcmSamples.Length) return -1;

            int remaining = pcmSamples.Length - sampleCursor;
            int targetChunk = Math.Max(2400, Math.Min(4410, base.SampleRate / 12));
            int count = Math.Min(remaining, Math.Min(targetChunk, buffer.Length));
            if (count <= 0) return -1;

            float garble = LiveGarble;
            bool muffled = LiveMuffled;
            bool useRadio = LiveRadioFilter;
            float staticScale = LiveStaticScale;

            float lossNorm = (garble >= 0.30f) ? Math.Clamp((garble - 0.30f) / 0.70f, 0f, 1f) : 0f;
            float degradation = (staticScale > 0f && lossNorm > 0f) ? Math.Clamp(lossNorm * staticScale, 0f, 1f) : 0f;

            float ampSum = 0f;
            for (int i = 0; i < count; i++)
            {
                float s = pcmSamples[sampleCursor + i] / 32767f;

                if (useRadio)
                {
                    s = radioHp.Process(s);
                    s = radioLp.Process(s);
                    s = (float)Math.Tanh(s * 1.25f);
                }

                if (degradation > 0.001f)
                {
                    if (dropSamplesRemaining <= 0)
                    {
                        dropSamplesRemaining = Math.Max(1, (int)(base.SampleRate * (0.032f + NextRand01() * 0.035f)));
                        float dropProb = Math.Clamp(lossNorm * 0.82f, 0f, 0.92f);
                        targetDropEnv = (NextRand01() < dropProb) ? (0.02f + NextRand01() * 0.14f) : 1.0f;
                    }
                    dropSamplesRemaining--;
                    currentDropEnv += (targetDropEnv - currentDropEnv) * 0.015f;

                    if (burstSamplesRemaining <= 0)
                    {
                        burstSamplesRemaining = Math.Max(1, (int)(base.SampleRate * (0.015f + NextRand01() * 0.025f)));
                        float burstProb = 0.25f + degradation * 0.55f;
                        targetBurstGain = (NextRand01() < burstProb) ? (0.75f + NextRand01() * 1.15f) : 0.20f;
                    }
                    burstSamplesRemaining--;
                    currentBurstGain += (targetBurstGain - currentBurstGain) * 0.025f;

                    // Overdrive & bandwidth narrowing
                    s = narrowLp.Process(s) * (1f - degradation * 0.65f) + s * (degradation * 0.35f);
                    float drive = 1.0f + degradation * 4.0f;
                    s = (float)Math.Tanh(s * drive);

                    // Digital sample-and-hold crunch on heavy interference
                    if (degradation > 0.35f)
                    {
                        int step = degradation > 0.70f ? 3 : 2;
                        if (holdCounter <= 0)
                        {
                            heldSample = s;
                            holdCounter = step;
                        }
                        holdCounter--;
                        float crunchBlend = Math.Clamp((degradation - 0.35f) * 1.15f, 0f, 0.72f);
                        s = s * (1f - crunchBlend) + heldSample * crunchBlend;
                    }

                    // Carrier AM flutter
                    phasePos += (27.0 + 19.0 * degradation) / base.SampleRate;
                    if (phasePos > 1.0) phasePos -= 1.0;
                    float flutter = 1.0f - (degradation * 0.45f) * (0.5f + 0.5f * (float)Math.Sin(phasePos * Math.PI * 2.0));

                    float voiceAtten = Math.Max(0.25f, 1.0f - degradation * 0.65f);
                    s = s * currentDropEnv * flutter * voiceAtten;

                    // Burst crackle & hiss that surges during signal dropouts
                    float white = NextRand01() * 2f - 1f;
                    float spiky = Math.Sign(white) * (float)Math.Pow(Math.Abs(white), Math.Max(1.0f, 2.2f - degradation * 0.8f));
                    float dropoutBoost = 1.0f + (1.0f - currentDropEnv) * (1.35f * degradation);
                    float noiseAmp = 0.018f + (float)Math.Pow(degradation, 1.15) * 0.38f;
                    float noise = staticHp.Process((white * 0.45f + spiky * 0.75f) * currentBurstGain * dropoutBoost * noiseAmp);
                    s += noise;
                }

                if (muffled)
                {
                    s = muffleLp.Process(s);
                }

                s = Math.Clamp(s, -1.0f, 1.0f);
                buffer[i] = (short)(s * 32767f);
                ampSum = Math.Max(ampSum, Math.Abs(s));
            }
            sampleCursor += count;
            CurrentAmplitude = ampSum;
            return count;
        }

        public override float GetAmplitudeAtPlaybackPos(int playbackPos)
        {
            return CurrentAmplitude;
        }
    }

    private sealed class ActiveVoiceChannel
    {
        public SoundChannel Channel;
        public Sound Sound;
        public Character Character;
        public string MsgType;
        public string TempFile;
        public double NextMuffleCheckTime;
        public float? ForcedGarble;
        public int? StaticIntensityOverride;
    }

    private sealed class PendingVoiceLoad
    {
        public Sound Sound;
        public Character Character;
        public int SafeVolume;
        public string MsgType;
        public string TempFile;
        public double TimeoutAt;
    }

    private sealed class RawChatEntry
    {
        public string RawText;
        public double Timestamp;
    }

    private static readonly ConcurrentDictionary<Character, RawChatEntry> rawChatHistory = new ConcurrentDictionary<Character, RawChatEntry>();

    private static readonly List<ActiveVoiceChannel> activeVoiceChannels = new List<ActiveVoiceChannel>();
    private static readonly List<PendingVoiceLoad> pendingVoiceLoads = new List<PendingVoiceLoad>();
    private static readonly ConcurrentDictionary<Character, double> playbackReservations = new ConcurrentDictionary<Character, double>();
    private static double radioReservationUntil = 0;
    private static string lastRenderedStatusText = null;
    private static bool? lastRenderedServerRunning = null;
    private static bool lastRenderedHasIssue = false;

    public static string HarmonyPatchError = null;
    public static string ServerDiagnosticReason = "";
    public static bool ServerPortConflict = false;
    public static bool ServerOutdated = false;
    private static int isCheckingServer = 0;
    private static bool wasEverConnected = false;
    private static string lastLoggedConnectError = "";
    private static int consecutiveTtsFailures = 0;

    private static readonly object logFileLock = new object();
    private static string cachedLogFilePath = null;
    private static bool logRotatedThisSession = false;
    private static readonly HashSet<string> reportedConflictKeys = new HashSet<string>();
    public static readonly List<string> ActiveConflicts = new List<string>();

    public static string GetLogFilePath()
    {
        if (!string.IsNullOrEmpty(cachedLogFilePath)) return cachedLogFilePath;
        string path = GetConfigFilePath("BaroVoices_TTS.log");
        if (string.IsNullOrEmpty(path) || path == "BaroVoices_TTS.log")
        {
            try
            {
                string fallbackDir = Path.Combine(Path.GetTempPath(), "BarotraumaTTS");
                if (!Directory.Exists(fallbackDir)) Directory.CreateDirectory(fallbackDir);
                path = Path.Combine(fallbackDir, "BaroVoices_TTS.log");
            }
            catch { }
        }
        cachedLogFilePath = path;
        return cachedLogFilePath;
    }

    public static void WriteLog(string level, string message, bool mirrorToConsole = false)
    {
        if (string.IsNullOrEmpty(message)) return;
        try
        {
            string normLevel = string.IsNullOrEmpty(level) ? "INFO" : level.ToUpperInvariant();
            bool alwaysWriteFile = normLevel == "ERROR" || normLevel == "WARN" || normLevel == "CONFLICT" || normLevel == "EVENT";

            if (DebugLogging || mirrorToConsole)
            {
                try
                {
                    if (normLevel == "ERROR") LuaCsLogger.LogError(message);
                    else LuaCsLogger.Log(message);
                }
                catch { }
            }

            if (!alwaysWriteFile && !DebugLogging) return;

            lock (logFileLock)
            {
                string logPath = GetLogFilePath();
                if (string.IsNullOrEmpty(logPath)) return;

                if (!logRotatedThisSession)
                {
                    logRotatedThisSession = true;
                    try
                    {
                        if (File.Exists(logPath) && new FileInfo(logPath).Length > 1024 * 1024)
                        {
                            string prevPath = Path.Combine(Path.GetDirectoryName(logPath) ?? "", "BaroVoices_TTS.prev.log");
                            if (File.Exists(prevPath)) File.Delete(prevPath);
                            File.Move(logPath, prevPath);
                        }
                    }
                    catch { }
                }

                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{normLevel}] {message}{Environment.NewLine}";
                File.AppendAllText(logPath, line, System.Text.Encoding.UTF8);
            }
        }
        catch { }
    }

    public static void Log(string message)
    {
        if (string.IsNullOrEmpty(message)) return;
        string level = "DEBUG";
        if (message.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) >= 0) level = "ERROR";
        else if (message.IndexOf("WARNING", StringComparison.OrdinalIgnoreCase) >= 0) level = "WARN";
        WriteLog(level, message, DebugLogging);
    }

    public static void OpenPathInOS(string targetPath)
    {
        try
        {
            if (string.IsNullOrEmpty(targetPath)) return;
            string fullPath = Path.GetFullPath(targetPath);
            if (IsUnixOrLinux() || IsMacOS())
            {
                string opener = IsMacOS() ? "open" : "xdg-open";
                Process.Start(new ProcessStartInfo
                {
                    FileName = opener,
                    Arguments = $"\"{fullPath}\"",
                    UseShellExecute = false
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = fullPath,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            WriteLog("ERROR", "[BaroVoices TTS] Failed to open path '" + targetPath + "': " + ex.Message);
        }
    }

    public static void OpenLogsFolder()
    {
        string logPath = GetLogFilePath();
        string dir = Path.GetDirectoryName(logPath);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            OpenPathInOS(dir);
        }
        else if (!string.IsNullOrEmpty(logPath) && File.Exists(logPath))
        {
            OpenPathInOS(logPath);
        }
    }

    private static ConcurrentQueue<Action> mainThreadActions = new ConcurrentQueue<Action>();

    public static void RunOnMainThread(Action action)
    {
        mainThreadActions.Enqueue(action);
    }

    public static void Update()
    {
        while (mainThreadActions.TryDequeue(out Action action))
        {
            try { action(); } 
            catch (Exception e) { TTSManager.Log("[BaroVoices TTS] MainThread Action Error: " + e.Message); }
        }

        double step = Timing.Step > 0 ? Timing.Step : (1.0 / 60.0);
        checkServerTimer -= (float)step;
        if (checkServerTimer <= 0f)
        {
            checkServerTimer = TTSModMenu.IsOpen ? 1.5f : (IsServerRunning ? 3.5f : 2.0f);
            CheckServerStatusAsync();
        }

        if (StatusLabelRef != null && StatusLabelRef.RectTransform != null && StatusLabelRef.RectTransform.Parent != null)
        {
            bool hasIssue = ServerPortConflict || ServerOutdated || ActiveConflicts.Count > 0;
            if (lastRenderedServerRunning != IsServerRunning || lastRenderedStatusText != ServerStatusText || lastRenderedHasIssue != hasIssue)
            {
                lastRenderedServerRunning = IsServerRunning;
                lastRenderedStatusText = ServerStatusText;
                lastRenderedHasIssue = hasIssue;
                StatusLabelRef.TextColor = ServerPortConflict
                    ? Color.Tomato
                    : ((ServerOutdated || ActiveConflicts.Count > 0) ? Color.Orange : (IsServerRunning ? Color.LimeGreen : Color.Tomato));
                string prefix = IsRussianLanguage ? "● Сервер: " : (IsChineseLanguage ? "● 服务器: " : "● Server: ");
                StatusLabelRef.Text = prefix + ServerStatusText;
            }
        }

        double now = Timing.TotalTime;

        ProcessPendingVoiceLoads(now);

        lock (activeVoiceChannels)
        {
            for (int i = activeVoiceChannels.Count - 1; i >= 0; i--)
            {
                var entry = activeVoiceChannels[i];
                var channel = entry.Channel;
                var character = entry.Character;
                var msgType = entry.MsgType;

                if (channel == null || !channel.IsPlaying)
                {
                    try { channel?.Dispose(); } catch { }
                    try { entry.Sound?.Dispose(); } catch { }
                    if (!string.IsNullOrEmpty(entry.TempFile))
                    {
                        string pathToDel = entry.TempFile;
                        try { if (File.Exists(pathToDel)) File.Delete(pathToDel); } catch { }
                    }
                    activeVoiceChannels.RemoveAt(i);
                }
                else if (entry.Sound is DynamicVoiceSound dynSound)
                {
                    if (msgType != "Radio" && character != null && !character.Removed)
                    {
                        channel.Position = new Vector3(character.WorldPosition.X, character.WorldPosition.Y, 0f);
                    }
                    if (now >= entry.NextMuffleCheckTime)
                    {
                        entry.NextMuffleCheckTime = now + 0.05; // 20Hz live DSP parameter updates
                        dynSound.LiveMuffled = ShouldMuffleLocalSpeech(character, msgType);
                        dynSound.LiveGarble = entry.ForcedGarble ?? ComputeLiveGarble(character, msgType);
                        dynSound.LiveStaticScale = (entry.StaticIntensityOverride ?? Settings.RadioStaticIntensity) / 100f;
                        dynSound.LiveRadioFilter = (msgType == "Radio" && Settings.EnableRadioFilter);
                    }
                }
                else if (character != null && !character.Removed)
                {
                    if (msgType != "Radio")
                    {
                        channel.Position = new Vector3(character.WorldPosition.X, character.WorldPosition.Y, 0f);
                    }
                    
                    if (msgType != "Radio" && msgType != "Preview" && Character.Controlled != null && now >= entry.NextMuffleCheckTime)
                    {
                        entry.NextMuffleCheckTime = now + 0.10;
                        channel.Muffled = ShouldMuffleLocalSpeech(character, msgType);
                    }
                }
            }
        }

        if (Settings.EnableVoiceQueue && (!characterVoiceQueues.IsEmpty || !globalVoiceQueue.IsEmpty))
        {
            // Check if radio channel is occupied by active playback or reservation
            bool isRadioBusy = (now < radioReservationUntil);
            if (!isRadioBusy)
            {
                lock (activeVoiceChannels)
                {
                    for (int i = 0; i < activeVoiceChannels.Count; i++)
                    {
                        var entry = activeVoiceChannels[i];
                        if (entry.MsgType == "Radio" && entry.Channel != null && entry.Channel.IsPlaying)
                        {
                            isRadioBusy = true;
                            radioReservationUntil = now + 0.20; // 200ms gap after radio speech
                            break;
                        }
                    }
                }
            }

            foreach (var kvp in characterVoiceQueues)
            {
                var ch = kvp.Key;
                var queue = kvp.Value;
                if (ch == null || ch.Removed)
                {
                    characterVoiceQueues.TryRemove(ch, out _);
                    playbackReservations.TryRemove(ch, out double _);
                    continue;
                }

                if (queue != null && !queue.IsEmpty)
                {
                    // If next audio is Radio and radio is busy, wait without blocking other sounds
                    if (isRadioBusy && queue.TryPeek(out var peekAudio) && peekAudio.MsgType == "Radio")
                    {
                        continue;
                    }

                    bool isSpeaking = false;
                    // Check reservation lock window (covers async sound loading and buffer startup)
                    if (playbackReservations.TryGetValue(ch, out double resUntil) && now < resUntil)
                    {
                        isSpeaking = true;
                    }
                    else
                    {
                        lock (activeVoiceChannels)
                        {
                            for (int i = 0; i < activeVoiceChannels.Count; i++)
                            {
                                var entry = activeVoiceChannels[i];
                                if (entry.Character == ch && entry.Channel != null && entry.Channel.IsPlaying)
                                {
                                    isSpeaking = true;
                                    playbackReservations[ch] = now + 0.20; // 200ms natural gap between phrases
                                    break;
                                }
                            }
                        }
                    }

                    if (!isSpeaking && queue.TryDequeue(out var nextAudio))
                    {
                        // Reserve slot immediately to prevent parallel dequeuing during sound startup
                        playbackReservations[ch] = now + 1.5;
                        if (nextAudio.MsgType == "Radio")
                        {
                            radioReservationUntil = now + 1.5;
                            isRadioBusy = true;
                        }
                        PlayWavBytes(nextAudio.Character, nextAudio.WavBytes, nextAudio.Volume, nextAudio.MsgType, nextAudio.Distance, nextAudio.ForcedGarble, nextAudio.StaticIntensityOverride);
                    }
                }
            }

            if (!globalVoiceQueue.IsEmpty)
            {
                bool isGlobalSpeaking = false;
                lock (activeVoiceChannels)
                {
                    for (int i = 0; i < activeVoiceChannels.Count; i++)
                    {
                        var entry = activeVoiceChannels[i];
                        if (entry.Character == null && entry.Channel != null && entry.Channel.IsPlaying)
                        {
                            isGlobalSpeaking = true;
                            break;
                        }
                    }
                }

                if (!isGlobalSpeaking && globalVoiceQueue.TryDequeue(out var globalAudio))
                {
                    PlayWavBytes(globalAudio.Character, globalAudio.WavBytes, globalAudio.Volume, globalAudio.MsgType, globalAudio.Distance, globalAudio.ForcedGarble, globalAudio.StaticIntensityOverride);
                }
            }
        }
    }
    public static List<string> GetAvailableVoices()
    {
        return new List<string> { "aidar", "baya", "kseniya", "xenia", "eugene", "ru_ruslan", "ru_denis", "en_0", "en_1", "en_2", "en_3", "en_4", "en_5", "en_6", "en_7", "en_13", "en_15", "en_22" };
    }

    private static void SendTTSRequest(Character character, string text, string voice, int rate, int volume, string msgType, float distance, int volumeBoost, string engine = "", int? staticIntensityOverride = null, float? forcedGarble = null)
    {
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                string finalEngine = string.IsNullOrEmpty(engine) ? Settings.TTSEngine : engine;
                string escapedText = text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");
                string radioFilterParam = Settings.EnableRadioFilter ? "true" : "false";
                int staticIntensity = staticIntensityOverride ?? Settings.RadioStaticIntensity;
                string json = $"{{\"text\":\"{escapedText}\",\"voice\":\"{voice}\",\"rate\":{rate},\"volume\":{volume},\"boost\":{volumeBoost},\"msg_type\":\"{msgType}\",\"distance\":{distance.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)},\"sample_rate\":{Settings.SampleRate},\"engine\":\"{finalEngine}\",\"radio_filter\":{radioFilterParam},\"static_intensity\":{staticIntensity},\"audio_format\":\"wav\"}}";
                var content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json");

                var response = await httpClient.PostAsync("http://127.0.0.1:5000/tts", content);
                if (response.IsSuccessStatusCode)
                {
                    consecutiveTtsFailures = 0;
                    if (response.Headers.TryGetValues("X-TTS-Fallback", out var fallbackValues))
                    {
                        foreach (var val in fallbackValues)
                        {
                            if (val != null && val.Trim().ToLower() == "true")
                            {
                                string reason = "";
                                if (response.Headers.TryGetValues("X-TTS-Fallback-Reason", out var reasonVals))
                                {
                                    reason = string.Join(" ", reasonVals);
                                }
                                NotifyFallback(reason);
                                break;
                            }
                        }
                    }

                    byte[] wavBytes = await response.Content.ReadAsByteArrayAsync();
                    if (msgType == "Preview" || forcedGarble.HasValue || !Settings.EnableVoiceQueue)
                    {
                        PlayWavBytes(character, wavBytes, volume, msgType, distance, forcedGarble, staticIntensityOverride);
                    }
                    else
                    {
                        var item = new QueuedVoiceAudio
                        {
                            Character = character,
                            WavBytes = wavBytes,
                            Volume = volume,
                            MsgType = msgType,
                            Distance = distance,
                            ForcedGarble = forcedGarble,
                            StaticIntensityOverride = staticIntensityOverride
                        };

                        if (character != null)
                        {
                            var q = characterVoiceQueues.GetOrAdd(character, _ => new ConcurrentQueue<QueuedVoiceAudio>());
                            if (q.Count < 5) q.Enqueue(item);
                        }
                        else
                        {
                            if (globalVoiceQueue.Count < 5) globalVoiceQueue.Enqueue(item);
                        }
                    }
                }
                else
                {
                    consecutiveTtsFailures++;
                    string bodyPreview = "";
                    try { bodyPreview = await response.Content.ReadAsStringAsync(); } catch { }
                    if (bodyPreview != null && bodyPreview.Length > 200) bodyPreview = bodyPreview.Substring(0, 200);
                    WriteLog("ERROR", $"[BaroVoices TTS] HTTP Error {(int)response.StatusCode} ({response.StatusCode}): {bodyPreview}");
                    if (consecutiveTtsFailures == 3)
                    {
                        NotifyConflictOnce("tts_http_fail", GetLoc(
                            "[BaroVoices TTS] [!] Сервер вернул ошибку при синтезе речи. Проверьте BaroVoices_TTS.log и Server/server.log.",
                            "[BaroVoices TTS] [!] 语音合成请求返回错误，请查看 BaroVoices_TTS.log 和 Server/server.log。",
                            "[BaroVoices TTS] [!] TTS server returned an HTTP error during synthesis. Check BaroVoices_TTS.log and Server/server.log."
                        ), Color.Orange);
                    }
                }
            }
            catch (Exception e)
            {
                consecutiveTtsFailures++;
                string errDetail = e.InnerException != null ? $"{e.GetType().Name}: {e.Message} ({e.InnerException.Message})" : $"{e.GetType().Name}: {e.Message}";
                WriteLog("ERROR", "[BaroVoices TTS] Network TTS Error: " + errDetail);
                if (consecutiveTtsFailures == 3)
                {
                    NotifyConflictOnce("tts_network_error", GetLoc(
                        "[BaroVoices TTS] [!] Нет связи с локальным сервером (127.0.0.1:5000). Если сервер запущен — откройте логи во вкладке Сервер.",
                        "[BaroVoices TTS] [!] 无法连接本地服务器 (127.0.0.1:5000)。若服务器已启动，请在服务器标签页打开日志排查。",
                        "[BaroVoices TTS] [!] Cannot reach local server (127.0.0.1:5000). Check Logs in the Server tab."
                    ), Color.Orange);
                }
            }
        });
    }

    private static DateTime lastFallbackNoticeTime = DateTime.MinValue;

    public static void ShowInGameNotice(string msg, Color color, float duration = 7.0f)
    {
        if (string.IsNullOrEmpty(msg)) return;
        RunOnMainThread(() =>
        {
            try
            {
                GUI.AddMessage(msg, color, duration);
            }
            catch { }

            try
            {
                ChatBox chatBox = GameMain.Client?.ChatBox ?? GameMain.GameSession?.CrewManager?.ChatBox;
                if (chatBox != null)
                {
                    chatBox.AddMessage(ChatMessage.Create("", msg, ChatMessageType.Server, null));
                }
            }
            catch { }
        });
    }

    public static void NotifyConflictOnce(string key, string localizedMsg, Color? color = null)
    {
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(localizedMsg)) return;
        bool isNew;
        lock (reportedConflictKeys)
        {
            isNew = reportedConflictKeys.Add(key);
            if (isNew && !ActiveConflicts.Contains(localizedMsg))
            {
                ActiveConflicts.Add(localizedMsg);
            }
        }
        if (isNew)
        {
            WriteLog("CONFLICT", $"[{key}] {localizedMsg}", true);
            ShowInGameNotice(localizedMsg, color ?? Color.Orange, 9.0f);
        }
    }

    public static void DetectEnvironmentConflicts()
    {
        try
        {
            if (!string.IsNullOrEmpty(HarmonyPatchError))
            {
                NotifyConflictOnce("harmony_init_fail", GetLoc(
                    $"[BaroVoices TTS] [!] Ошибка Harmony-патча: {HarmonyPatchError}. Часть функций (меню/синхронизация чата) может не работать.",
                    $"[BaroVoices TTS] [!] Harmony 补丁初始化失败：{HarmonyPatchError}。",
                    $"[BaroVoices TTS] [!] Harmony patch failed: {HarmonyPatchError}. UI or chat sync may not work."
                ), Color.Tomato);
            }

            // Check duplicate enabled mod packages
            try
            {
                int enabledCount = 0;
                List<string> enabledPaths = new List<string>();
                foreach (var pkg in ContentPackageManager.EnabledPackages.All)
                {
                    if (pkg?.Name != null && pkg.Name.IndexOf("barovoices", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        enabledCount++;
                        enabledPaths.Add(pkg.Name + " (" + (pkg.Dir ?? "?") + ")");
                    }
                }
                WriteLog("INFO", "[BaroVoices TTS] Enabled matching packages: " + enabledCount + (enabledPaths.Count > 0 ? " -> " + string.Join("; ", enabledPaths) : ""));
                if (enabledCount > 1)
                {
                    NotifyConflictOnce("duplicate_mod", GetLoc(
                        "[BaroVoices TTS] [!] КОНФЛИКТ: включено сразу несколько копий мода BaroVoices TTS (например Workshop + LocalMods). Отключите лишнюю копию!",
                        "[BaroVoices TTS] [!] 冲突警告：同时启用了多份 BaroVoices TTS 模组（如工坊版 + 本地版），请禁用重复副本！",
                        "[BaroVoices TTS] [!] CONFLICT: Multiple BaroVoices TTS packages are enabled (e.g. Workshop + LocalMods). Disable one copy!"
                    ), Color.Tomato);
                }
            }
            catch (Exception ex)
            {
                WriteLog("WARN", "[BaroVoices TTS] Package scan skipped: " + ex.Message);
            }

            // Check third-party Harmony conflicts on ChatMessage.ApplyDistanceEffect
            try
            {
                var applyDistMethod = typeof(ChatMessage).GetMethod(
                    "ApplyDistanceEffect",
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    new Type[] { typeof(string), typeof(ChatMessageType), typeof(Character), typeof(Character) },
                    null
                );
                if (applyDistMethod != null)
                {
                    var info = Harmony.GetPatchInfo(applyDistMethod);
                    if (info != null)
                    {
                        var externalOwners = new HashSet<string>();
                        foreach (var p in info.Prefixes) if (!string.IsNullOrEmpty(p?.owner) && p.owner != "ttsmod.ui") externalOwners.Add(p.owner);
                        foreach (var p in info.Postfixes) if (!string.IsNullOrEmpty(p?.owner) && p.owner != "ttsmod.ui") externalOwners.Add(p.owner);
                        if (externalOwners.Count > 0)
                        {
                            string owners = string.Join(", ", externalOwners);
                            NotifyConflictOnce("harmony_chat_conflict_" + owners, GetLoc(
                                $"[BaroVoices TTS] [!] КОНФЛИКТ ЧАТА: другой мод ({owners}) также меняет ApplyDistanceEffect. Возможен сбой синхронизации рации/помех.",
                                $"[BaroVoices TTS] [!] 聊天补丁冲突：其他模组 ({owners}) 也在修改 ApplyDistanceEffect，可能影响无线电杂音同步。",
                                $"[BaroVoices TTS] [!] CHAT CONFLICT: Another mod ({owners}) also patches ApplyDistanceEffect. Radio/chat sync may conflict."
                            ), Color.Orange);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog("WARN", "[BaroVoices TTS] Harmony conflict scan failed: " + ex.Message);
            }

            // Check server files presence
            bool isUnix = IsUnixOrLinux() || IsMacOS();
            string scriptPath = TTSModMenu.GetModPath(isUnix ? "start_server.sh" : "start_server.bat");
            string pyPath = TTSModMenu.GetModPath(Path.Combine("Server", "silero_server.py"));
            WriteLog("INFO", $"[BaroVoices TTS] Mod files check: script='{scriptPath}' ({File.Exists(scriptPath)}), server='{pyPath}' ({File.Exists(pyPath)})");
            if (!File.Exists(pyPath) || !File.Exists(scriptPath))
            {
                NotifyConflictOnce("missing_server_files", GetLoc(
                    "[BaroVoices TTS] [!] Не найдены файлы сервера (Server/silero_server.py или скрипт запуска). Проверьте целостность папки мода.",
                    "[BaroVoices TTS] [!] 未找到服务端文件 (Server/silero_server.py 或启动脚本)，请检查模组完整性。",
                    "[BaroVoices TTS] [!] Missing TTS server files (Server/silero_server.py or launch script). Verify mod folder integrity."
                ), Color.Tomato);
            }
        }
        catch (Exception ex)
        {
            WriteLog("ERROR", "[BaroVoices TTS] DetectEnvironmentConflicts error: " + ex.Message);
        }
    }

    public static void NotifyFallback(string reason = "")
    {
        try
        {
            if ((DateTime.UtcNow - lastFallbackNoticeTime).TotalSeconds < 20) return;
            lastFallbackNoticeTime = DateTime.UtcNow;

            string msg = GetLoc(
                "[BaroVoices TTS] [!] Ошибка Piper: голос временно переключён на Silero.",
                "[BaroVoices TTS] [!] Piper 合成异常：已自动切换至 Silero 引擎。",
                "[BaroVoices TTS] [!] Piper synthesis failed: temporarily fallen back to Silero."
            );

            ShowInGameNotice(msg, Color.Orange, 6.0f);
            WriteLog("WARN", "[BaroVoices TTS] Fallback notification sent: " + msg + (string.IsNullOrEmpty(reason) ? "" : " (" + reason + ")"));
        }
        catch (Exception ex)
        {
            WriteLog("ERROR", "[BaroVoices TTS] NotifyFallback error: " + ex.Message);
        }
    }

    public static string ServerStatusText = "Checking...";
    public static bool IsServerRunning = false;
    public static GUITextBlock StatusLabelRef = null;
    public static bool IsRussianLanguage = false;
    public static bool IsChineseLanguage = false;

    public static string GetLoc(string ru, string zh, string en)
    {
        if (IsRussianLanguage) return ru;
        if (IsChineseLanguage) return zh;
        return en;
    }
    private static float checkServerTimer = 0f;

    public static async void CheckServerStatusAsync()
    {
        if (System.Threading.Interlocked.CompareExchange(ref isCheckingServer, 1, 0) != 0) return;
        try
        {
            using (var cts = new System.Threading.CancellationTokenSource(4000))
            {
                var response = await httpClient.GetAsync("http://127.0.0.1:5000/voices", cts.Token);
                string body = "";
                try { body = await response.Content.ReadAsStringAsync(); } catch { }

                if (response.IsSuccessStatusCode && body != null && body.IndexOf("BaroVoicesTTS", StringComparison.Ordinal) >= 0)
                {
                    bool newlyConnected = !IsServerRunning || ServerPortConflict;
                    IsServerRunning = true;
                    ServerPortConflict = false;
                    ServerOutdated = false;
                    ServerDiagnosticReason = "";
                    wasEverConnected = true;
                    lastLoggedConnectError = "";
                    ServerStatusText = GetLoc("Работает (OK)", "运行正常 (OK)", "Running (OK)");
                    if (newlyConnected)
                    {
                        WriteLog("EVENT", "[BaroVoices TTS] Connected cleanly to BaroVoicesTTS server on 127.0.0.1:5000.");
                    }
                }
                else if (response.IsSuccessStatusCode && body != null && body.IndexOf("\"status\"", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    bool newlyConnected = !IsServerRunning;
                    IsServerRunning = true;
                    ServerPortConflict = false;
                    ServerOutdated = true;
                    ServerDiagnosticReason = "Outdated silero_server.py (< 1.2.7)";
                    wasEverConnected = true;
                    lastLoggedConnectError = "";
                    ServerStatusText = GetLoc("Устарел (обновите сервер)", "服务端版本过旧", "Outdated Server");
                    if (newlyConnected)
                    {
                        WriteLog("WARN", "[BaroVoices TTS] Connected to legacy silero_server.py without service handshake.");
                    }
                    NotifyConflictOnce("server_outdated", GetLoc(
                        "[BaroVoices TTS] [!] Запущен старый silero_server.py — перезапустите сервер из обновлённой папки мода для динамической рации.",
                        "[BaroVoices TTS] [!] 检测到旧版 silero_server.py，请从新版模组目录重启服务器。",
                        "[BaroVoices TTS] [!] Legacy silero_server.py detected — restart the server from the updated mod folder for dynamic radio static."
                    ), Color.Orange);
                }
                else
                {
                    IsServerRunning = false;
                    ServerPortConflict = true;
                    ServerOutdated = false;
                    ServerDiagnosticReason = $"HTTP {(int)response.StatusCode} from 127.0.0.1:5000 (not BaroVoicesTTS)";
                    ServerStatusText = GetLoc("Конфликт порта 5000!", "5000 端口冲突!", "Port 5000 Conflict!");
                    WriteLog("CONFLICT", "[BaroVoices TTS] Port 5000 occupied by non-BaroVoices responder: " + ServerDiagnosticReason);
                    NotifyConflictOnce("port_5000_conflict", GetLoc(
                        $"[BaroVoices TTS] [!] КОНФЛИКТ ПОРТА 5000: на 127.0.0.1:5000 отвечает другая программа (HTTP {(int)response.StatusCode}). Закройте её и перезапустите TTS-сервер!",
                        $"[BaroVoices TTS] [!] 5000 端口冲突：127.0.0.1:5000 被其他程序占用 (HTTP {(int)response.StatusCode})，请关闭冲突程序并重启服务器！",
                        $"[BaroVoices TTS] [!] PORT 5000 CONFLICT: Another app is responding on 127.0.0.1:5000 (HTTP {(int)response.StatusCode}). Close it and restart TTS server!"
                    ), Color.Tomato);
                }
            }
        }
        catch (Exception ex)
        {
            IsServerRunning = false;
            ServerPortConflict = false;
            ServerOutdated = false;
            string detail = ex.InnerException != null ? $"{ex.InnerException.GetType().Name}: {ex.InnerException.Message}" : $"{ex.GetType().Name}: {ex.Message}";
            ServerDiagnosticReason = detail;
            ServerStatusText = GetLoc("Не запущен", "未运行", "Not running");
            if (lastLoggedConnectError != detail)
            {
                lastLoggedConnectError = detail;
                WriteLog("WARN", "[BaroVoices TTS] Server status check failed (127.0.0.1:5000): " + detail);
            }
            if (wasEverConnected)
            {
                wasEverConnected = false;
                NotifyConflictOnce("server_lost", GetLoc(
                    "[BaroVoices TTS] [!] Потеряна связь с локальным TTS-сервером (127.0.0.1:5000). Проверьте окно сервера и логи.",
                    "[BaroVoices TTS] [!] 与本地 TTS 服务器 (127.0.0.1:5000) 的连接已断开，请检查服务器窗口及日志。",
                    "[BaroVoices TTS] [!] Lost connection to local TTS server (127.0.0.1:5000). Check the server console and logs."
                ), Color.Orange);
            }
        }
        finally
        {
            System.Threading.Interlocked.Exchange(ref isCheckingServer, 0);
        }
    }

    public static bool OnApplyDistanceEffectPrefix(string message, ChatMessageType type, Character sender, Character receiver, ref string __result)
    {
        try
        {
            if (sender != null && !string.IsNullOrEmpty(message))
            {
                rawChatHistory[sender] = new RawChatEntry
                {
                    RawText = message,
                    Timestamp = Timing.TotalTime
                };
            }

            // Only override vanilla chat garbling if ForceRadioMode is on or a custom RadioEffectiveRange is set
            if ((Settings.ForceRadioMode || Settings.RadioEffectiveRange > 0) &&
                sender != null && receiver != null &&
                (type == ChatMessageType.Default || type == ChatMessageType.Radio || type == ChatMessageType.Order))
            {
                ChatMessageType effectiveType = Settings.ForceRadioMode ? ChatMessageType.Radio : type;
                float garble = ComputeChatGarbleAmount(effectiveType, sender, receiver);
                __result = ChatMessage.ApplyDistanceEffect(message, garble);
                return false;
            }
        }
        catch { }
        return true;
    }

    private static bool HasLetterOrDigit(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsLetterOrDigit(text[i])) return true;
        }
        return false;
    }

    private static string ResolveRawChatText(Character character, string chatText)
    {
        if (character == null || string.IsNullOrEmpty(chatText)) return chatText;
        if (rawChatHistory.TryGetValue(character, out var entry) && entry != null && !string.IsNullOrEmpty(entry.RawText))
        {
            if (Timing.TotalTime - entry.Timestamp <= 3.0)
            {
                // Always prefer the ungarbled original if it has no dashes or chatText contains dashes
                if (chatText.IndexOf('-') >= 0 || entry.RawText.Length >= chatText.Length)
                {
                    return entry.RawText;
                }
            }
        }
        return chatText;
    }

    private static bool TryGetConnectedRadios(Character listener, Character speaker, out WifiComponent listenerRadio, out WifiComponent speakerRadio)
    {
        listenerRadio = null;
        speakerRadio = null;
        if (listener?.Inventory == null || speaker?.Inventory == null || listener.IsDead) return false;

        try
        {
            foreach (Item lItem in listener.Inventory.AllItems)
            {
                if (lItem == null || !listener.HasEquippedItem(lItem)) continue;
                var lWifi = lItem.GetComponent<WifiComponent>();
                if (lWifi == null || !lWifi.LinkToChat) continue;

                foreach (Item sItem in speaker.Inventory.AllItems)
                {
                    if (sItem == null || !speaker.HasEquippedItem(sItem)) continue;
                    var sWifi = sItem.GetComponent<WifiComponent>();
                    if (sWifi == null || !sWifi.LinkToChat) continue;

                    if (lWifi.CanReceive(sWifi))
                    {
                        listenerRadio = lWifi;
                        speakerRadio = sWifi;
                        return true;
                    }
                }
            }
        }
        catch { }
        return false;
    }

    private static float ComputeChatGarbleAmount(ChatMessageType type, Character sender, Character receiver)
    {
        if (sender == null || receiver == null || sender == receiver) return 0f;

        float range = 2200f;
        if (type == ChatMessageType.Default && sender.SpeechImpediment > 0f)
        {
            range *= Math.Max(0f, 1f - sender.SpeechImpediment / 100f);
        }

        if (type == ChatMessageType.Radio || type == ChatMessageType.Order)
        {
            if (TryGetConnectedRadios(receiver, sender, out var lWifi, out var sWifi))
            {
                float radioRange = Settings.RadioEffectiveRange > 0 ? Math.Min(sWifi.Range, Settings.RadioEffectiveRange) : sWifi.Range;
                float g = ChatMessage.GetGarbleAmount(lWifi.Item, sWifi.Item, radioRange, 0f);
                if (sender.SpeechImpediment > 0f)
                {
                    g = Math.Max(g, sender.SpeechImpediment / 100f);
                }
                return g;
            }
            else if (Settings.ForceRadioMode)
            {
                // Even without equipped headsets when ForceRadioMode is enabled, use RadioEffectiveRange (or 3500f fallback if > 0)
                float effRange = Settings.RadioEffectiveRange > 0 ? Settings.RadioEffectiveRange : 35000f;
                return ChatMessage.GetGarbleAmount(receiver, sender, effRange, 0f);
            }
        }

        return ChatMessage.GetGarbleAmount(receiver, sender, range, 3f);
    }

    private static float ComputeLiveGarble(Character speaker, string msgType)
    {
        if (msgType == "Preview") return 0f;
        var listener = Character.Controlled;
        if (speaker == null || listener == null || speaker == listener) return 0f;

        ChatMessageType type = ChatMessageType.Default;
        if (msgType == "Radio") type = ChatMessageType.Radio;
        else if (msgType == "Order") type = ChatMessageType.Order;

        return ComputeChatGarbleAmount(type, speaker, listener);
    }

    private static bool TryParseWavPcm16(byte[] bytes, out short[] samples, out int sampleRate)
    {
        samples = null;
        sampleRate = 0;
        if (bytes == null || bytes.Length < 44) return false;
        // "RIFF" ... "WAVE"
        if (bytes[0] != 'R' || bytes[1] != 'I' || bytes[2] != 'F' || bytes[3] != 'F') return false;
        if (bytes[8] != 'W' || bytes[9] != 'A' || bytes[10] != 'V' || bytes[11] != 'E') return false;

        int pos = 12;
        int channels = 1;
        int bitsPerSample = 16;
        int dataOffset = -1;
        int dataSize = 0;

        while (pos + 8 <= bytes.Length)
        {
            string chunkId = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            int chunkSize = BitConverter.ToInt32(bytes, pos + 4);
            int payloadPos = pos + 8;
            if (chunkSize < 0 || payloadPos + chunkSize > bytes.Length)
            {
                chunkSize = Math.Max(0, bytes.Length - payloadPos);
            }

            if (chunkId == "fmt " && chunkSize >= 16)
            {
                channels = BitConverter.ToInt16(bytes, payloadPos + 2);
                sampleRate = BitConverter.ToInt32(bytes, payloadPos + 4);
                bitsPerSample = BitConverter.ToInt16(bytes, payloadPos + 14);
            }
            else if (chunkId == "data")
            {
                dataOffset = payloadPos;
                dataSize = chunkSize;
                break;
            }
            pos = payloadPos + chunkSize + (chunkSize & 1);
        }

        if (dataOffset < 0 || dataSize <= 0 || bitsPerSample != 16 || sampleRate <= 0 || channels <= 0)
            return false;

        int totalFrames = dataSize / (2 * channels);
        if (totalFrames <= 0) return false;

        short[] mono = new short[totalFrames];
        for (int i = 0; i < totalFrames; i++)
        {
            int offset = dataOffset + i * 2 * channels;
            if (channels == 1)
            {
                mono[i] = BitConverter.ToInt16(bytes, offset);
            }
            else
            {
                int sum = 0;
                for (int c = 0; c < channels; c++) sum += BitConverter.ToInt16(bytes, offset + c * 2);
                mono[i] = (short)(sum / channels);
            }
        }

        // Upsample cleanly to 48kHz so 4410-sample OpenAL chunks are only ~91ms (fast real-time response to movement!)
        if (sampleRate < 48000)
        {
            int targetRate = 48000;
            int outLen = (int)((long)totalFrames * targetRate / sampleRate);
            if (outLen > totalFrames)
            {
                short[] upsampled = new short[outLen];
                double ratio = (double)(totalFrames - 1) / Math.Max(1, outLen - 1);
                for (int i = 0; i < outLen; i++)
                {
                    double srcPos = i * ratio;
                    int i0 = (int)srcPos;
                    int i1 = Math.Min(i0 + 1, totalFrames - 1);
                    double frac = srcPos - i0;
                    upsampled[i] = (short)(mono[i0] + (mono[i1] - mono[i0]) * frac);
                }
                samples = upsampled;
                sampleRate = targetRate;
                return true;
            }
        }

        samples = mono;
        return true;
    }

    private static void PlayWavBytes(Character character, byte[] wavBytes, int volume, string msgType, float distance, float? forcedGarble = null, int? staticIntensityOverride = null)
    {
        try
        {
            int safeVolume = Math.Max(10, volume);

            if (TryParseWavPcm16(wavBytes, out short[] pcmSamples, out int pcmRate))
            {
                TTSManager.Log($"[BaroVoices TTS] PlayWavBytes: Parsed WAV PCM ({pcmSamples.Length} samples @ {pcmRate}Hz). Volume: {safeVolume}");
                RunOnMainThread(() => StartDynamicPlaybackOnMainThread(character, pcmSamples, pcmRate, safeVolume, msgType, forcedGarble, staticIntensityOverride));
                return;
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "BarotraumaTTS");
            if (!Directory.Exists(tempDir)) Directory.CreateDirectory(tempDir);

            string tempFile = Path.Combine(tempDir, "tts_" + Guid.NewGuid().ToString("N") + ".ogg");
            File.WriteAllBytes(tempFile, wavBytes);

            TTSManager.Log($"[BaroVoices TTS] PlayWavBytes: Saved temp file {tempFile}. Volume: {safeVolume}");

            RunOnMainThread(() => StartSoundPlaybackOnMainThread(character, tempFile, safeVolume, msgType, forcedGarble, staticIntensityOverride));
        }
        catch (Exception ex)
        {
            if (character != null) playbackReservations.TryRemove(character, out double _);
            if (msgType == "Radio") radioReservationUntil = 0;
            TTSManager.Log("[BaroVoices TTS] PlayWavBytes Error: " + ex.Message);
        }
    }

    private static void StartDynamicPlaybackOnMainThread(Character character, short[] pcmSamples, int pcmRate, int safeVolume, string msgType, float? forcedGarble, int? staticIntensityOverride)
    {
        try
        {
            var sm = GameMain.SoundManager;
            if (sm == null || sm.Disabled)
            {
                if (character != null) playbackReservations.TryRemove(character, out double _);
                if (msgType == "Radio") radioReservationUntil = 0;
                return;
            }

            var dynSound = new DynamicVoiceSound(sm, pcmSamples, pcmRate)
            {
                LiveGarble = forcedGarble ?? ComputeLiveGarble(character, msgType),
                LiveMuffled = ShouldMuffleLocalSpeech(character, msgType),
                LiveStaticScale = (staticIntensityOverride ?? Settings.RadioStaticIntensity) / 100f,
                LiveRadioFilter = (msgType == "Radio" && Settings.EnableRadioFilter)
            };

            float gain = (safeVolume / 100f) * 2.5f;
            Vector2 pos = character != null ? character.WorldPosition : (Character.Controlled != null ? Character.Controlled.WorldPosition : Vector2.Zero);

            var channel = (msgType == "Radio" || msgType == "Preview" || forcedGarble.HasValue || character == null)
                ? dynSound.Play(null, gain, 1f, false)
                : dynSound.Play(gain, 2200f, pos, false);

            if (channel != null && channel.IsPlaying)
            {
                lock (activeVoiceChannels)
                {
                    activeVoiceChannels.Add(new ActiveVoiceChannel
                    {
                        Channel = channel,
                        Sound = dynSound,
                        Character = character,
                        MsgType = msgType,
                        TempFile = null,
                        NextMuffleCheckTime = Timing.TotalTime + 0.05,
                        ForcedGarble = forcedGarble,
                        StaticIntensityOverride = staticIntensityOverride
                    });
                }
                if (character != null) playbackReservations[character] = Timing.TotalTime + 0.20;
                if (msgType == "Radio") radioReservationUntil = Timing.TotalTime + 0.20;
                TTSManager.Log("[BaroVoices TTS] SUCCESS: DynamicVoiceSound streaming started.");
            }
            else
            {
                try { channel?.Dispose(); } catch { }
                try { dynSound.Dispose(); } catch { }
                if (character != null) playbackReservations.TryRemove(character, out double _);
                if (msgType == "Radio") radioReservationUntil = 0;
                TTSManager.Log("[BaroVoices TTS] ERROR: DynamicVoiceSound.Play() returned null or stopped.");
            }
        }
        catch (Exception ex)
        {
            if (character != null) playbackReservations.TryRemove(character, out double _);
            if (msgType == "Radio") radioReservationUntil = 0;
            TTSManager.Log("[BaroVoices TTS] StartDynamicPlayback Error: " + ex.Message);
        }
    }

    private static void StartSoundPlaybackOnMainThread(Character character, string tempFile, int safeVolume, string msgType, float? forcedGarble = null, int? staticIntensityOverride = null)
    {
        try
        {
            var sound = GameMain.SoundManager?.LoadSound(tempFile, false);
            if (sound == null)
            {
                if (character != null) playbackReservations.TryRemove(character, out double _);
                if (msgType == "Radio") radioReservationUntil = 0;
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
                TTSManager.Log("[BaroVoices TTS] ERROR: LoadSound returned null.");
                return;
            }

            if (!sound.Loading)
            {
                PlayLoadedSound(sound, character, tempFile, safeVolume, msgType);
                return;
            }

            double now = Timing.TotalTime;
            if (character != null) playbackReservations[character] = now + 2.5;
            if (msgType == "Radio") radioReservationUntil = now + 2.5;

            lock (pendingVoiceLoads)
            {
                pendingVoiceLoads.Add(new PendingVoiceLoad
                {
                    Sound = sound,
                    Character = character,
                    SafeVolume = safeVolume,
                    MsgType = msgType,
                    TempFile = tempFile,
                    TimeoutAt = now + 5.0
                });
            }
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            if (character != null) playbackReservations.TryRemove(character, out double _);
            if (msgType == "Radio") radioReservationUntil = 0;
            TTSManager.Log("[BaroVoices TTS] StartSoundPlayback Error: " + ex.Message);
        }
    }

    private static void ProcessPendingVoiceLoads(double now)
    {
        List<PendingVoiceLoad> ready = null;
        lock (pendingVoiceLoads)
        {
            if (pendingVoiceLoads.Count == 0) return;
            for (int i = pendingVoiceLoads.Count - 1; i >= 0; i--)
            {
                var item = pendingVoiceLoads[i];
                if (item.Sound == null || item.Sound.Disposed || now > item.TimeoutAt)
                {
                    pendingVoiceLoads.RemoveAt(i);
                    try { item.Sound?.Dispose(); } catch { }
                    try { if (!string.IsNullOrEmpty(item.TempFile) && File.Exists(item.TempFile)) File.Delete(item.TempFile); } catch { }
                    if (item.Character != null) playbackReservations.TryRemove(item.Character, out double _);
                    if (item.MsgType == "Radio") radioReservationUntil = 0;
                    TTSManager.Log("[BaroVoices TTS] WARNING: Timed out waiting for sound decode.");
                }
                else if (!item.Sound.Loading)
                {
                    pendingVoiceLoads.RemoveAt(i);
                    ready ??= new List<PendingVoiceLoad>();
                    ready.Add(item);
                }
            }
        }

        if (ready != null)
        {
            foreach (var item in ready)
            {
                PlayLoadedSound(item.Sound, item.Character, item.TempFile, item.SafeVolume, item.MsgType);
            }
        }
    }

    private static bool ShouldMuffleLocalSpeech(Character speaker, string msgType)
    {
        if (msgType == "Radio" || msgType == "Preview")
        {
            return false;
        }

        if (Settings.EnableSuitMuffle)
        {
            if (msgType == "MuffledLocal") return true;

            var listener = Character.Controlled;
            if (listener != null)
            {
                if (IsWearingHelmetOrClosedSuit(listener)) return true;
                if (listener.AnimController != null && listener.AnimController.HeadInWater) return true;
            }

            if (speaker != null)
            {
                if (IsWearingHelmetOrClosedSuit(speaker)) return true;
                if (speaker.AnimController != null && speaker.AnimController.HeadInWater) return true;
            }
        }

        if (Settings.EnableRoomMuffle && speaker != null && Character.Controlled != null)
        {
            bool isDifferentHull = speaker.CurrentHull != Character.Controlled.CurrentHull;
            if (!isDifferentHull) return false;

            if (speaker.CurrentHull != null && Character.Controlled.CurrentHull != null)
            {
                try
                {
                    foreach (var gap in speaker.CurrentHull.ConnectedGaps)
                    {
                        if (gap.IsRoomToRoom && gap.Open > 0.1f)
                        {
                            foreach (var linked in gap.linkedTo)
                            {
                                if (linked == Character.Controlled.CurrentHull)
                                {
                                    return false;
                                }
                            }
                        }
                    }
                }
                catch { }
            }
            return true;
        }

        return false;
    }

    private static void PlayLoadedSound(Sound sound, Character character, string tempFile, int safeVolume, string msgType)
    {
        try
        {
            float gain = (safeVolume / 100f) * 2.5f;
            Vector2 pos = character != null ? character.WorldPosition : (Character.Controlled != null ? Character.Controlled.WorldPosition : Vector2.Zero);
            bool initialMuffle = ShouldMuffleLocalSpeech(character, msgType);

            var channel = (msgType == "Radio" || msgType == "Preview" || character == null)
                ? sound.Play(null, gain, 1f, initialMuffle)
                : sound.Play(gain, 2200f, pos, initialMuffle);

            if (channel != null && channel.IsPlaying)
            {
                channel.Muffled = initialMuffle;

                lock (activeVoiceChannels)
                {
                    activeVoiceChannels.Add(new ActiveVoiceChannel
                    {
                        Channel = channel,
                        Sound = sound,
                        Character = character,
                        MsgType = msgType,
                        TempFile = tempFile,
                        NextMuffleCheckTime = Timing.TotalTime + 0.10
                    });
                }
                if (character != null) playbackReservations[character] = Timing.TotalTime + 0.20;
                if (msgType == "Radio") radioReservationUntil = Timing.TotalTime + 0.20;
                TTSManager.Log("[BaroVoices TTS] SUCCESS: Audio channel started playing.");
            }
            else
            {
                try { channel?.Dispose(); } catch { }
                try { sound?.Dispose(); } catch { }
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
                if (character != null) playbackReservations.TryRemove(character, out double _);
                if (msgType == "Radio") radioReservationUntil = 0;
                TTSManager.Log("[BaroVoices TTS] ERROR: sound.Play() failed or did not start.");
            }
        }
        catch (Exception ex)
        {
            try { sound?.Dispose(); } catch { }
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            if (character != null) playbackReservations.TryRemove(character, out double _);
            if (msgType == "Radio") radioReservationUntil = 0;
            TTSManager.Log("[BaroVoices TTS] PlayLoadedSound Error: " + ex.Message);
        }
    }

    private static void ParseEmotions(string text, ref int volumeBoost)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        
        int upperCount = 0;
        int letterCount = 0;
        foreach (char c in text)
        {
            if (char.IsLetter(c))
            {
                letterCount++;
                if (char.IsUpper(c)) upperCount++;
            }
        }
        

        if (letterCount > 3 && upperCount > letterCount * 0.6f)
        {
            volumeBoost += 35; 
        }
    }

    private static readonly Identifier TagDivingHelmet = new Identifier("divinghelmet");
    private static readonly Identifier TagDeepDiving = new Identifier("deepdiving");
    private static readonly Identifier TagDiving = new Identifier("diving");
    private static readonly Identifier TagDivingMask = new Identifier("divingmask");
    private static readonly Identifier TagMask = new Identifier("mask");
    private static readonly Identifier TagDivingSuit = new Identifier("divingsuit");
    private static readonly Identifier TagDeepDivingLarge = new Identifier("deepdivinglarge");

    private static readonly FieldInfo WearableLimbTypeField = typeof(Barotrauma.Items.Components.Wearable).GetField("limbType", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    public static bool IsWearingHelmetOrClosedSuit(Character character)
    {
        if (character == null) return false;

        try
        {
            // 1. If character has their face covered by status effects (helmets, masks, vanilla suits)
            if (character.HideFace) return true;

            if (character.Inventory == null) return false;

            // 2. Check Head slot directly for diving helmet, diving mask, or breathing gear
            Item headItem = character.Inventory.GetItemInLimbSlot(InvSlotType.Head);
            if (headItem != null)
            {
                if (headItem.HasTag(TagDivingHelmet) || headItem.HasTag(TagDeepDiving) || 
                    headItem.HasTag(TagDiving) || headItem.HasTag(TagDivingMask) || 
                    headItem.HasTag(TagMask) || headItem.HasTag(TagDivingSuit))
                {
                    return true;
                }
            }

            // 3. Check OuterClothes (Suit) slot
            Item outerItem = character.Inventory.GetItemInLimbSlot(InvSlotType.OuterClothes);
            if (outerItem != null)
            {
                if (outerItem.HasTag(TagDivingSuit) || outerItem.HasTag(TagDeepDiving) || outerItem.HasTag(TagDeepDivingLarge))
                {
                    // Check if this outer suit has an integrated head cover (like vanilla suits)
                    // or is a modular body suit without head coverage (like Tidebreakers)
                    var wearable = outerItem.GetComponent<Barotrauma.Items.Components.Wearable>();
                    if (wearable != null && WearableLimbTypeField != null && WearableLimbTypeField.GetValue(wearable) is LimbType[] limbs)
                    {
                        if (Array.IndexOf(limbs, LimbType.Head) >= 0)
                        {
                            return true; // Suit has integrated head/helmet piece
                        }
                        return false; // Modular suit body without head piece (Tidebreakers)
                    }

                    // Fallback: only consider muffled if head is also covered
                    if (headItem != null) return true;
                }
            }
        }
        catch { }

        return false;
    }

    private static void CheckCharacterState(Character character, ref int rate, ref int volumeBoost, ref string msgType)
    {
        if (character == null) return;

        // 1. Health & Oxygen Immersion
        try 
        {
            // Low health (< 30%): quieter and slightly slower (exhausted/weak voice)
            if (character.HealthPercentage < 30f && character.HealthPercentage > 0f)
            {
                volumeBoost -= 30;
                rate -= 2;
            }

            // Low Oxygen / Suffocation (< 40%): gasping for air
            if (character.Oxygen < 40f && character.Oxygen > 0f)
            {
                volumeBoost -= 20;
                rate -= 1;
            }
        }
        catch { }

        // 2. Suit & Water Muffling
        try 
        {
            if (Settings.EnableSuitMuffle)
            {
                if (character.AnimController != null && character.AnimController.HeadInWater)
                {
                    if (msgType != "Radio") msgType = "MuffledLocal";
                }
                else if (IsWearingHelmetOrClosedSuit(character))
                {
                    if (msgType != "Radio") msgType = "MuffledLocal";
                }
            }
        }
        catch { }
    }

    public static int GetDeterministicHashCode(string str)
    {
        if (string.IsNullOrEmpty(str)) return 0;
        uint hash = 2166136261;
        for (int i = 0; i < str.Length; i++)
        {
            hash ^= (uint)str[i];
            hash *= 16777619;
        }
        return unchecked((int)hash);
    }

    public static string GetDeterministicBotVoice(string charName, bool isFemale)
    {
        int hash = (GetDeterministicHashCode(charName) & 0x7FFFFFFF);
        if (IsChineseLanguage)
        {
            if (isFemale)
            {
                string[] zhFemale = { "zh_xiao_ya", "zh_xiao_ya_medic", "zh_chaowen", "zh_chaowen_captain", "zh_chaowen_engineer" };
                return zhFemale[hash % zhFemale.Length];
            }
            else
            {
                string[] zhMale = { "zh_huayan", "zh_huayan_officer", "zh_huayan_cadet" };
                return zhMale[hash % zhMale.Length];
            }
        }
        if (isFemale)
        {
            string[] sileroFemale = { "baya", "kseniya", "xenia" };
            return sileroFemale[hash % sileroFemale.Length];
        }
        else
        {
            string[] sileroMale = { "aidar", "eugene" };
            return sileroMale[hash % sileroMale.Length];
        }
    }

    private static string NormalizeMessageType(string msgType)
    {
        if (string.IsNullOrEmpty(msgType)) return "Default";
        if (Enum.TryParse<ChatMessageType>(msgType, true, out var parsed))
        {
            return parsed.ToString();
        }
        return msgType;
    }

    public static void Speak(Character character, string text, string msgType = "Default")
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (character == null) return;
        msgType = NormalizeMessageType(msgType);
        if (text.StartsWith("[BaroVoices", StringComparison.OrdinalIgnoreCase) || text.StartsWith("[TTS", StringComparison.OrdinalIgnoreCase)) return;
        if (msgType == "Server" || msgType == "MessageBox" || msgType == "Console" || msgType == "ServerMessageBox" || msgType == "ServerMessageBoxInGame" || msgType == "Error" || msgType == "Dead" || msgType == "ServerLog" || msgType == "BlockedBySpamFilter") return;
        if (character.IsBot && !Settings.EnableBotTTS) return;
        if (Settings.ForceRadioMode && msgType != "Preview") msgType = "Radio";
        text = ResolveRawChatText(character, text);
        if (text.IndexOf('-') >= 0 && !HasLetterOrDigit(text)) return;
        string charName = character.Name;

        if (character.IsBot)
        {
            string botVoice = "aidar";
            string botEngine = "silero";
            int botSpeed = 0;

            if (BotVoices.TryGetValue(charName, out var assignment) && assignment != null)
            {
                botVoice = string.IsNullOrEmpty(assignment.VoiceId) ? "aidar" : assignment.VoiceId;
                botEngine = string.IsNullOrEmpty(assignment.Engine) ? "silero" : assignment.Engine;
                botSpeed = assignment.Speed;
            }
            else if (Settings.EnableUniqueVoices)
            {
                bool isFemale = IsFemaleCharacter(character);
                botVoice = GetDeterministicBotVoice(charName, isFemale);
                botEngine = (IsChineseLanguage || botVoice.StartsWith("zh_")) ? "piper" : "silero";
            }

            float botDistance = 0f;
            Vector2 lPos = Character.Controlled != null ? Character.Controlled.WorldPosition : (GameMain.GameScreen.Cam != null ? GameMain.GameScreen.Cam.WorldViewCenter : Vector2.Zero);
            if (lPos != Vector2.Zero)
            {
                botDistance = Vector2.Distance(lPos, character.WorldPosition);
            }

            if (msgType != "Radio" && botDistance > 4000f)
            {
                TTSManager.Log($"[BaroVoices TTS] Skipped bot generation for {charName}. Too far away ({botDistance}).");
                return;
            }

            int finalRate = Settings.BaseRate + botSpeed;
            int finalVolume = Settings.GlobalVolume;
            int finalBoost = Settings.VolumeBoost;
            string finalMsgType = msgType;

            ParseEmotions(text, ref finalBoost);
            CheckCharacterState(character, ref finalRate, ref finalBoost, ref finalMsgType);

            SendTTSRequest(character, text, botVoice, finalRate, finalVolume, finalMsgType, botDistance, finalBoost, botEngine);
            return;
        }

        string voice = Settings.VoiceName;
        if (string.IsNullOrEmpty(voice)) voice = "baya";
        string playerEngine = "";
        int pFinalRate = Settings.BaseRate;
        
        if (character != null && character == Character.Controlled)
        {
            if (GameMain.IsSingleplayer && BotVoices.TryGetValue(charName, out var spAssign) && spAssign != null)
            {
                voice = string.IsNullOrEmpty(spAssign.VoiceId) ? "aidar" : spAssign.VoiceId;
                playerEngine = string.IsNullOrEmpty(spAssign.Engine) ? "silero" : spAssign.Engine;
                pFinalRate = Settings.BaseRate + spAssign.Speed;
            }
            else
            {
                voice = Settings.VoiceName;
                if (string.IsNullOrEmpty(voice)) voice = "baya";
                playerEngine = Settings.TTSEngine;
                pFinalRate = Settings.BaseRate + Settings.MySpeed;
            }
        }
        else if (Settings.EnableUniqueVoices)
        {
            int hash = character != null ? character.ID : (GetDeterministicHashCode(charName) & 0x7FFFFFFF);
            if (character != null && character.Info != null)
            {
                if (IsFemaleCharacter(character))
                {
                    string[] femaleVoices = { "baya", "kseniya", "xenia" };
                    voice = femaleVoices[hash % femaleVoices.Length];
                }
                else
                {
                    string[] maleVoices = { "aidar", "eugene" };
                    voice = maleVoices[hash % maleVoices.Length];
                }
            }
            else
            {
                string[] maleVoices = { "aidar", "eugene" };
                voice = maleVoices[hash % maleVoices.Length];
            }
        }
        
        float distance = 0f;
        Vector2 listenerPos = Character.Controlled != null ? Character.Controlled.WorldPosition : (GameMain.GameScreen.Cam != null ? GameMain.GameScreen.Cam.WorldViewCenter : Vector2.Zero);
        if (character != null && listenerPos != Vector2.Zero)
        {
            distance = Vector2.Distance(listenerPos, character.WorldPosition);
        }

        if (msgType != "Radio" && distance > 4000f)
        {
            TTSManager.Log($"[BaroVoices TTS] Skipped generation for {charName}. Too far away ({distance}).");
            return;
        }

        int pFinalVolume = Settings.GlobalVolume;
        int pFinalBoost = Settings.VolumeBoost;
        string pFinalMsgType = msgType;

        ParseEmotions(text, ref pFinalBoost);
        CheckCharacterState(character, ref pFinalRate, ref pFinalBoost, ref pFinalMsgType);

        SendTTSRequest(character, text, voice, pFinalRate, pFinalVolume, pFinalMsgType, distance, pFinalBoost, playerEngine);
    }

    public static void SpeakWithCustom(Character character, string text, string customVoice, int customRate, string msgType = "Default", string customEngine = "")
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (character == null) return;
        msgType = NormalizeMessageType(msgType);
        if (text.StartsWith("[BaroVoices", StringComparison.OrdinalIgnoreCase) || text.StartsWith("[TTS", StringComparison.OrdinalIgnoreCase)) return;
        if (msgType == "Server" || msgType == "MessageBox" || msgType == "Console" || msgType == "ServerMessageBox" || msgType == "ServerMessageBoxInGame" || msgType == "Error" || msgType == "Dead" || msgType == "ServerLog" || msgType == "BlockedBySpamFilter") return;
        if (character.IsBot && !Settings.EnableBotTTS) return;
        if (character.IsBot)
        {
            Speak(character, text, msgType);
            return;
        }
        if (Settings.ForceRadioMode && msgType != "Preview") msgType = "Radio";
        text = ResolveRawChatText(character, text);
        if (text.IndexOf('-') >= 0 && !HasLetterOrDigit(text)) return;
        
        string voice = string.IsNullOrEmpty(customVoice) ? "baya" : customVoice;
        string engine = customEngine;
        if (character.IsBot && string.IsNullOrEmpty(engine))
        {
            engine = "silero";
        }
        
        float distance = 0f;
        Vector2 listenerPos = Character.Controlled != null ? Character.Controlled.WorldPosition : (GameMain.GameScreen.Cam != null ? GameMain.GameScreen.Cam.WorldViewCenter : Vector2.Zero);
        if (character != null && listenerPos != Vector2.Zero)
        {
            distance = Vector2.Distance(listenerPos, character.WorldPosition);
        }

        if (msgType != "Radio" && distance > 4000f)
        {
            TTSManager.Log($"[BaroVoices TTS] Skipped custom generation for {character?.Name}. Too far away ({distance}).");
            return;
        }

        int finalRate = Settings.BaseRate + customRate;
        int finalVolume = Settings.GlobalVolume;
        int finalBoost = Settings.VolumeBoost;
        string finalMsgType = msgType;

        ParseEmotions(text, ref finalBoost);
        CheckCharacterState(character, ref finalRate, ref finalBoost, ref finalMsgType);

        SendTTSRequest(character, text, voice, finalRate, finalVolume, finalMsgType, distance, finalBoost, engine);
    }

    public static void PreviewVoice(string text, string voice, int speed, string engine)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        int finalRate = Settings.BaseRate + speed;
        int finalVolume = Settings.GlobalVolume;
        int finalBoost = Settings.VolumeBoost;
        string finalEngine = string.IsNullOrEmpty(engine) ? Settings.TTSEngine : engine;
        string finalVoice = string.IsNullOrEmpty(voice) ? "baya" : voice;

        TTSManager.Log($"[BaroVoices TTS] PreviewVoice: text='{text}', voice='{finalVoice}', engine='{finalEngine}'");
        SendTTSRequest(null, text, finalVoice, finalRate, finalVolume, "Preview", 0f, finalBoost, finalEngine);
    }

    public static void PreviewRadio(string text, string voice, int speed, string engine, float distance, int staticIntensity, float? garbleOverride = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        int finalRate = Settings.BaseRate + speed;
        int finalVolume = Settings.GlobalVolume;
        int finalBoost = Settings.VolumeBoost;
        string finalEngine = string.IsNullOrEmpty(engine) ? Settings.TTSEngine : engine;
        string finalVoice = string.IsNullOrEmpty(voice) ? "baya" : voice;

        TTSManager.Log($"[BaroVoices TTS] PreviewRadio: distance={distance}, static={staticIntensity}%, garble={garbleOverride}");
        SendTTSRequest(null, text, finalVoice, finalRate, finalVolume, "Radio", distance, finalBoost, finalEngine, staticIntensity, garbleOverride);
    }

    public static void DetectGameLanguage()
    {
        bool isRussian = false;
        bool isChinese = false;
        try
        {
            string langStr = GameSettings.CurrentConfig.Language.Value.Value ?? GameSettings.CurrentConfig.Language.ToString() ?? "";
            langStr = langStr.ToLowerInvariant();
            if (langStr.Contains("ru")) isRussian = true;
            if (langStr.Contains("chinese") || langStr.Contains("zh")) isChinese = true;
        }
        catch { }
        IsRussianLanguage = isRussian;
        IsChineseLanguage = isChinese;
    }

    public static void CleanupTempAudioFiles()
    {
        try
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "BarotraumaTTS");
            if (Directory.Exists(tempDir))
            {
                foreach (var file in Directory.GetFiles(tempDir, "tts_*.ogg"))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch { }
    }

    public static void Initialize()
    {
        DetectGameLanguage();
        CleanupTempAudioFiles();
        LoadSettings();
        LoadBotVoices();
        WriteLog("EVENT", $"=== BaroVoices TTS v1.2.9 initialized | OS={Environment.OSVersion} | Lang={(IsRussianLanguage ? "ru" : (IsChineseLanguage ? "zh" : "en"))} | Debug={DebugLogging} ===");
        DetectEnvironmentConflicts();
    }

    public static void Shutdown()
    {
        lock (pendingVoiceLoads)
        {
            for (int i = pendingVoiceLoads.Count - 1; i >= 0; i--)
            {
                try { pendingVoiceLoads[i].Sound?.Dispose(); } catch { }
            }
            pendingVoiceLoads.Clear();
        }
        lock (activeVoiceChannels)
        {
            for (int i = activeVoiceChannels.Count - 1; i >= 0; i--)
            {
                var entry = activeVoiceChannels[i];
                try { entry.Channel?.Dispose(); } catch { }
                try { entry.Sound?.Dispose(); } catch { }
            }
            activeVoiceChannels.Clear();
        }
        characterVoiceQueues.Clear();
        playbackReservations.Clear();
        rawChatHistory.Clear();
        while (globalVoiceQueue.TryDequeue(out _)) { }
        CleanupTempAudioFiles();
    }

    public static bool IsMacOS()
    {
        try
        {
            if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX))
                return true;
        }
        catch { }
        return System.Environment.OSVersion.Platform == PlatformID.MacOSX || (System.Environment.OSVersion.Platform == PlatformID.Unix && System.IO.Directory.Exists("/Applications"));
    }

    public static bool IsUnixOrLinux()
    {
        try
        {
            if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux))
                return true;
        }
        catch { }
        return System.Environment.OSVersion.Platform == PlatformID.Unix;
    }

    public static string GetScriptPath(string scriptName)
    {
        List<string> rootDirs = new List<string> 
        { 
            "LocalMods", 
            "WorkshopMods/Installed",
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Daedalic Entertainment GmbH", "Barotrauma", "WorkshopMods", "Installed")
        };

        try
        {
            string homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(homeDir))
            {
                rootDirs.Add(System.IO.Path.Combine(homeDir, ".local", "share", "Daedalic Entertainment GmbH", "Barotrauma", "WorkshopMods", "Installed"));
                rootDirs.Add(System.IO.Path.Combine(homeDir, "Library", "Application Support", "Daedalic Entertainment GmbH", "Barotrauma", "WorkshopMods", "Installed"));
            }
        }
        catch { }

        foreach (var root in rootDirs)
        {
            if (System.IO.Directory.Exists(root))
            {
                foreach (var dir in System.IO.Directory.GetDirectories(root))
                {
                    string p = System.IO.Path.Combine(dir, scriptName);
                    if (System.IO.File.Exists(p) && System.IO.File.Exists(System.IO.Path.Combine(dir, "Server", "silero_server.py"))) 
                        return p;
                }
            }
        }
        return "LocalMods/BaroVoices TTS/" + scriptName;
    }

    public static string GetConfigDirectory()
    {
        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
            {
                string dir = Path.Combine(localAppData, "Daedalic Entertainment GmbH", "Barotrauma", "BaroVoices");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }
        catch { }
        return "";
    }

    public static string GetConfigFilePath(string fileName)
    {
        string dir = GetConfigDirectory();
        if (!string.IsNullOrEmpty(dir))
        {
            string newPath = Path.Combine(dir, fileName);
            if (!File.Exists(newPath) && File.Exists(fileName))
            {
                try { File.Copy(fileName, newPath, true); } catch { }
            }
            return newPath;
        }
        return fileName;
    }

    private static void LoadSettings()
    {
        try
        {
            Settings = new TTSSettings();
            string path = GetConfigFilePath("TTSModSettings.txt");
            if (System.IO.File.Exists(path))
            {
                string[] lines = System.IO.File.ReadAllLines(path);
                foreach(string line in lines)
                {
                    string[] parts = line.Split('=');
                    if (parts.Length == 2)
                    {
                        string k = parts[0];
                        string v = parts[1];
                        if (k == "GlobalVolume" && int.TryParse(v, out int gv)) Settings.GlobalVolume = gv;
                        if (k == "VolumeBoost" && int.TryParse(v, out int vb)) Settings.VolumeBoost = vb;
                        if (k == "BaseRate" && int.TryParse(v, out int br)) Settings.BaseRate = br;
                        if (k == "EnableUniqueVoices" && bool.TryParse(v, out bool eu)) Settings.EnableUniqueVoices = eu;
                        if (k == "MyPitch" && int.TryParse(v, out int mp)) Settings.MyPitch = mp;
                        if (k == "MySpeed" && int.TryParse(v, out int ms)) Settings.MySpeed = ms;
                        if (k == "VoiceName") Settings.VoiceName = v;
                        if (k == "DebugLogging" && bool.TryParse(v, out bool dl)) Settings.DebugLogging = dl;
                        if (k == "EnableBotTTS" && bool.TryParse(v, out bool ebt)) Settings.EnableBotTTS = ebt;
                        if (k == "SampleRate" && int.TryParse(v, out int sr)) Settings.SampleRate = sr;
                        if (k == "TTSEngine") Settings.TTSEngine = v;
                        if (k == "EnableVoiceQueue" && bool.TryParse(v, out bool evq)) Settings.EnableVoiceQueue = evq;
                        if (k == "EnableSuitMuffle" && bool.TryParse(v, out bool esm)) Settings.EnableSuitMuffle = esm;
                        if (k == "EnableRoomMuffle" && bool.TryParse(v, out bool erm)) Settings.EnableRoomMuffle = erm;
                        if (k == "EnableRadioFilter" && bool.TryParse(v, out bool erf)) Settings.EnableRadioFilter = erf;
                        if (k == "ForceRadioMode" && bool.TryParse(v, out bool frm)) Settings.ForceRadioMode = frm;
                        if (k == "RadioStaticIntensity" && int.TryParse(v, out int rsi)) Settings.RadioStaticIntensity = Math.Max(0, Math.Min(200, rsi));
                        if (k == "RadioEffectiveRange" && int.TryParse(v, out int rer)) Settings.RadioEffectiveRange = Math.Max(0, Math.Min(15000, rer));
                    }
                }
            }
            else
            {
                SaveSettings();
            }
        }
        catch (Exception ex)
        {
            TTSManager.Log("[BaroVoices TTS] LoadSettings Error: " + ex.Message);
        }
    }

    public static void SaveSettings()
    {
        try
        {
            string[] lines = {
                "GlobalVolume=" + Settings.GlobalVolume,
                "VolumeBoost=" + Settings.VolumeBoost,
                "BaseRate=" + Settings.BaseRate,
                "EnableUniqueVoices=" + Settings.EnableUniqueVoices,
                "MyPitch=" + Settings.MyPitch,
                "MySpeed=" + Settings.MySpeed,
                "VoiceName=" + Settings.VoiceName,
                "DebugLogging=" + Settings.DebugLogging,
                "EnableBotTTS=" + Settings.EnableBotTTS,
                "SampleRate=" + Settings.SampleRate,
                "TTSEngine=" + Settings.TTSEngine,
                "EnableVoiceQueue=" + Settings.EnableVoiceQueue,
                "EnableSuitMuffle=" + Settings.EnableSuitMuffle,
                "EnableRoomMuffle=" + Settings.EnableRoomMuffle,
                "EnableRadioFilter=" + Settings.EnableRadioFilter,
                "ForceRadioMode=" + Settings.ForceRadioMode,
                "RadioStaticIntensity=" + Settings.RadioStaticIntensity,
                "RadioEffectiveRange=" + Settings.RadioEffectiveRange
            };
            System.IO.File.WriteAllLines(GetConfigFilePath("TTSModSettings.txt"), lines);
        }
        catch (Exception ex)
        {
            LuaCsLogger.LogError("[BaroVoices TTS] Failed to save settings: " + ex.Message);
        }
    }

    public static void LoadBotVoices()
    {
        try
        {
            BotVoices.Clear();
            string path = GetConfigFilePath("TTSBotVoices.txt");
            if (File.Exists(path))
            {
                string[] lines = File.ReadAllLines(path);
                foreach (string line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
                    string[] parts = line.Split('=');
                    if (parts.Length == 2)
                    {
                        string botName = parts[0].Trim();
                        // Поддержка как запятой (штатный формат), так и двоеточия (для гибкости миграции):
                        string[] vals = parts[1].Split(new char[] { ',', ':' });
                        string vId = vals.Length > 0 && !string.IsNullOrWhiteSpace(vals[0]) ? vals[0].Trim() : "aidar";
                        string eng = vals.Length > 1 && !string.IsNullOrWhiteSpace(vals[1]) ? vals[1].Trim() : "silero";
                        int spd = 0;
                        if (vals.Length > 2) int.TryParse(vals[2].Trim(), out spd);
                        bool isLocked = vals.Length > 3 && bool.TryParse(vals[3].Trim(), out bool locked) && locked;
                        BotVoices[botName] = new BotVoiceAssignment
                        {
                            BotName = botName,
                            VoiceId = vId,
                            Engine = string.IsNullOrEmpty(eng) ? "silero" : eng,
                            Speed = spd,
                            IsLocked = isLocked
                        };
                    }
                }
            }
        }
        catch (Exception ex)
        {
            TTSManager.Log("[BaroVoices TTS] LoadBotVoices Error: " + ex.Message);
        }
    }

    public static void SaveBotVoices()
    {
        try
        {
            string path = GetConfigFilePath("TTSBotVoices.txt");
            var lines = new List<string> { "# BaroVoices TTS - Bot Voice Catalog Assignments", "# BotName=VoiceId,Engine,Speed,IsLocked" };
            foreach (var kvp in BotVoices)
            {
                if (kvp.Value != null)
                {
                    lines.Add($"{kvp.Key}={kvp.Value.VoiceId},{kvp.Value.Engine},{kvp.Value.Speed},{(kvp.Value.IsLocked ? "true" : "false")}");
                }
            }
            File.WriteAllLines(path, lines);
        }
        catch (Exception ex)
        {
            LuaCsLogger.LogError("[BaroVoices TTS] Failed to save bot voices: " + ex.Message);
        }
    }
}
public static class TTSModMenu
{
    private static GUIFrame currentFrame;
    public static bool IsOpen => currentFrame != null;

    private static Sprite cachedPosterSprite;
    private static Sprite cachedPlaySprite;
    private static Sprite cachedLockedSprite;
    private static Sprite cachedUnlockedSprite;
    private static readonly Sprite[] cachedTabSprites = new Sprite[7];

    private static Sprite GetOrCreatePosterSprite(string posterPath)
    {
        if (cachedPosterSprite == null && File.Exists(posterPath))
        {
            cachedPosterSprite = new Sprite(posterPath, Vector2.Zero);
        }
        return cachedPosterSprite;
    }

    private static Sprite GetOrCreatePlaySprite(string iconAtlasPath)
    {
        if (cachedPlaySprite == null && File.Exists(iconAtlasPath))
        {
            cachedPlaySprite = new Sprite(iconAtlasPath, new Rectangle(384, 0, 64, 64), null, 0f);
        }
        return cachedPlaySprite;
    }

    private static Sprite GetOrCreateLockSprite(string iconAtlasPath, bool isLocked)
    {
        if (!File.Exists(iconAtlasPath)) return null;
        if (isLocked)
        {
            if (cachedLockedSprite == null)
                cachedLockedSprite = new Sprite(iconAtlasPath, new Rectangle(512, 0, 64, 64), null, 0f);
            return cachedLockedSprite;
        }
        else
        {
            if (cachedUnlockedSprite == null)
                cachedUnlockedSprite = new Sprite(iconAtlasPath, new Rectangle(576, 0, 64, 64), null, 0f);
            return cachedUnlockedSprite;
        }
    }

    private static Sprite GetOrCreateTabSprite(int index, string iconAtlasPath, Rectangle srcRect)
    {
        if (index >= 0 && index < cachedTabSprites.Length && cachedTabSprites[index] == null && File.Exists(iconAtlasPath))
        {
            cachedTabSprites[index] = new Sprite(iconAtlasPath, srcRect, null, 0f);
        }
        return (index >= 0 && index < cachedTabSprites.Length) ? cachedTabSprites[index] : null;
    }

    public static void DisposeAssets()
    {
        try { cachedPosterSprite?.Remove(); } catch { }
        cachedPosterSprite = null;
        try { cachedPlaySprite?.Remove(); } catch { }
        cachedPlaySprite = null;
        try { cachedLockedSprite?.Remove(); } catch { }
        cachedLockedSprite = null;
        try { cachedUnlockedSprite?.Remove(); } catch { }
        cachedUnlockedSprite = null;
        for (int i = 0; i < cachedTabSprites.Length; i++)
        {
            try { cachedTabSprites[i]?.Remove(); } catch { }
            cachedTabSprites[i] = null;
        }
    }

    private static List<GUIComponent> GetChildren(GUIComponent component)
    {
        List<GUIComponent> list = new List<GUIComponent>();
        if (component == null) return list;
        foreach (GUIComponent child in component.Children)
        {
            list.Add(child);
        }
        return list;
    }

    public static void OnTogglePauseMenu()
    {
        try
        {
            if (GUI.PauseMenuOpen)
            {
                GUIFrame pauseMenu = GUI.PauseMenu;
                if (pauseMenu == null) return;

                GUIFrame innerFrame = null;
                foreach (GUIComponent child in pauseMenu.Children)
                {
                    if (child is GUIFrame frame && frame.CountChildren > 0)
                    {
                        innerFrame = frame;
                        break;
                    }
                }
                if (innerFrame == null) return;

                GUILayoutGroup buttonContainer = null;
                foreach (GUIComponent child in innerFrame.Children)
                {
                    if (child is GUILayoutGroup layoutGroup)
                    {
                        buttonContainer = layoutGroup;
                        break;
                    }
                }
                if (buttonContainer == null) return;

                foreach (GUIComponent existing in buttonContainer.Children)
                {
                    if (existing is GUIButton existingBtn && existingBtn.Text == "BaroVoices TTS")
                    {
                        return;
                    }
                }

                GUIButton btn = new GUIButton(new RectTransform(new Vector2(1f, 0.1f), buttonContainer.RectTransform), "BaroVoices TTS", Alignment.Center, "GUIButton");
                btn.OnClicked = (b, userdata) =>
                {
                    try
                    {
                        ToggleMenu();
                    }
                    catch (Exception ex)
                    {
                        LuaCsLogger.LogError("[BaroVoices TTS] Click error: " + ex.Message);
                    }
                    return true;
                };

                try
                {
                    var textBlocks = new List<GUITextBlock>();
                    foreach (GUIComponent c in buttonContainer.Children)
                    {
                        if (c is GUIButton gb && gb.TextBlock != null) textBlocks.Add(gb.TextBlock);
                    }
                    if (textBlocks.Count > 0)
                    {
                        GUITextBlock.AutoScaleAndNormalize(textBlocks);
                    }
                    int minHeight = Math.Max(innerFrame.RectTransform.MinSize.Y, (int)(buttonContainer.CountChildren * 52 * GUI.Scale));
                    innerFrame.RectTransform.MinSize = new Point(innerFrame.RectTransform.MinSize.X, minHeight);
                }
                catch { }
            }
            else
            {
                CloseMenu();
            }
        }
        catch (Exception e)
        {
            LuaCsLogger.LogError("[BaroVoices TTS] Error in OnTogglePauseMenu: " + e.Message);
        }
    }

    public static void CloseMenu()
    {
        try 
        {
            if (currentFrame != null)
            {
                TTSManager.Log("[BaroVoices TTS] CloseMenu: Removing currentFrame");
                if (currentFrame.RectTransform != null)
                {
                    currentFrame.RectTransform.Parent = null;
                }
            }
        }
        catch { }
        finally 
        {
            currentFrame = null;
        }
    }

    public static string GetModPath(string relativePath)
    {
        try
        {
            if (File.Exists(relativePath) || Directory.Exists(relativePath))
                return relativePath;

            // 1. Direct check: Steam Workshop installed path for Windows, Linux, and macOS (Mod ID: 3743418569)
            try
            {
                // Windows: %LOCALAPPDATA%\Daedalic Entertainment GmbH\Barotrauma\WorkshopMods\Installed\3743418569
                string winWorkshop = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Daedalic Entertainment GmbH", "Barotrauma", "WorkshopMods", "Installed", "3743418569", relativePath);
                if (File.Exists(winWorkshop) || Directory.Exists(winWorkshop))
                    return winWorkshop;

                string homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(homeDir))
                {
                    // Linux: ~/.local/share/Daedalic Entertainment GmbH/Barotrauma/WorkshopMods/Installed/3743418569
                    string linuxWorkshop = Path.Combine(homeDir, ".local", "share", "Daedalic Entertainment GmbH", "Barotrauma", "WorkshopMods", "Installed", "3743418569", relativePath);
                    if (File.Exists(linuxWorkshop) || Directory.Exists(linuxWorkshop))
                        return linuxWorkshop;

                    // macOS: ~/Library/Application Support/Daedalic Entertainment GmbH/Barotrauma/WorkshopMods/Installed/3743418569
                    string macWorkshop = Path.Combine(homeDir, "Library", "Application Support", "Daedalic Entertainment GmbH", "Barotrauma", "WorkshopMods", "Installed", "3743418569", relativePath);
                    if (File.Exists(macWorkshop) || Directory.Exists(macWorkshop))
                        return macWorkshop;
                }
            }
            catch { }

            // 2. Direct check: LocalMods
            string pLocal = Path.Combine("LocalMods", "BaroVoices TTS", relativePath);
            if (File.Exists(pLocal) || Directory.Exists(pLocal)) return pLocal;

            // 3. Check WorkshopMods and standard Barotrauma root locations (v1.2.2 scanner)
            List<string> rootDirs = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Daedalic Entertainment GmbH", "Barotrauma", "WorkshopMods", "Installed"),
                "WorkshopMods/Installed",
                "WorkshopMods",
                "LocalMods",
                "../workshop/content/602960",
                "../../workshop/content/602960"
            };

            try
            {
                string homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(homeDir))
                {
                    rootDirs.Add(Path.Combine(homeDir, ".local", "share", "Daedalic Entertainment GmbH", "Barotrauma", "WorkshopMods", "Installed"));
                    rootDirs.Add(Path.Combine(homeDir, "Library", "Application Support", "Daedalic Entertainment GmbH", "Barotrauma", "WorkshopMods", "Installed"));
                }
            }
            catch { }

            foreach (var root in rootDirs)
            {
                if (Directory.Exists(root))
                {
                    string targetId = Path.Combine(root, "3743418569", relativePath);
                    if (File.Exists(targetId) || Directory.Exists(targetId)) return targetId;

                    string targetName = Path.Combine(root, "BaroVoices TTS", relativePath);
                    if (File.Exists(targetName) || Directory.Exists(targetName)) return targetName;

                    foreach (var dir in Directory.GetDirectories(root))
                    {
                        string p = Path.Combine(dir, relativePath);
                        if (File.Exists(p) || Directory.Exists(p))
                        {
                            if (File.Exists(Path.Combine(dir, "start_server.bat")) ||
                                File.Exists(Path.Combine(dir, "Server", "silero_server.py")) ||
                                File.Exists(Path.Combine(dir, "filelist.xml")))
                            {
                                return p;
                            }
                        }
                    }
                }
            }

            // 4. Assembly location fallback
            string asmLoc = Path.GetDirectoryName(typeof(TTSModPlugin).Assembly.Location);
            if (!string.IsNullOrEmpty(asmLoc))
            {
                string pAsm = Path.GetFullPath(Path.Combine(asmLoc, "..", "..", relativePath));
                if (File.Exists(pAsm) || Directory.Exists(pAsm)) return pAsm;
            }
        }
        catch { }

        return Path.Combine("LocalMods", "BaroVoices TTS", relativePath);
    }

    public static bool StartServerProcess()
    {
        try
        {
            int p = (int)Environment.OSVersion.Platform;
            bool isUnix = (p == 4) || (p == 6) || (p == 128);
            bool isMac = isUnix && (Environment.OSVersion.Platform == PlatformID.MacOSX || Directory.Exists("/Applications"));
            bool isLinux = isUnix && !isMac;

            string scriptName = isUnix ? "start_server.sh" : "start_server.bat";
            string scriptPath = GetModPath(scriptName);

            if (!File.Exists(scriptPath))
            {
                TTSManager.Log("[BaroVoices TTS] StartServer: Script not found: " + scriptPath);
                return false;
            }

            string fullPath = Path.GetFullPath(scriptPath);
            string langArg = TTSManager.IsRussianLanguage ? "ru" : (TTSManager.IsChineseLanguage ? "zh" : "en");
            string workDir = Path.GetDirectoryName(fullPath);

            if (isMac)
            {
                try { Process.Start("chmod", $"+x \"{fullPath}\""); } catch { }
                string appleScript = $"tell application \"Terminal\" to do script \"bash '{fullPath}' {langArg}\"";
                Process.Start(new ProcessStartInfo
                {
                    FileName = "osascript",
                    Arguments = $"-e \"{appleScript}\"",
                    UseShellExecute = false
                });
            }
            else if (isLinux)
            {
                try { Process.Start("chmod", $"+x \"{fullPath}\""); } catch { }
                Process.Start(new ProcessStartInfo
                {
                    FileName = "/bin/bash",
                    Arguments = $"-c \"x-terminal-emulator -e \\\"bash '{fullPath}' {langArg}\\\" || gnome-terminal -- bash '{fullPath}' {langArg} || konsole -e bash '{fullPath}' {langArg} || xfce4-terminal -e \\\"bash '{fullPath}' {langArg}\\\" || alacritty -e bash '{fullPath}' {langArg} || kitty bash '{fullPath}' {langArg} || xterm -e bash '{fullPath}' {langArg}\"",
                    UseShellExecute = false,
                    WorkingDirectory = workDir
                });
            }
            else
            {
                Process.Start("cmd.exe", $"/c start \"\" \"{fullPath}\" {langArg}");
            }

            TTSManager.Log("[BaroVoices TTS] StartServer: Launched " + fullPath);
            return true;
        }
        catch (Exception ex)
        {
            TTSManager.Log("[BaroVoices TTS] StartServer error: " + ex.Message);
            return false;
        }
    }

    private static int activeTab = 0;
    private static List<GUIButton> tabButtons = new List<GUIButton>();

    public static void ToggleMenu()
    {
        try
        {
            if (currentFrame != null)
            {
                TTSManager.Log("[BaroVoices TTS] ToggleMenu: Frame exists, closing it.");
                CloseMenu();
                return;
            }

            TTSManager.Log("[BaroVoices TTS] ToggleMenu: Initializing Vocal Terminal...");

            TTSManager.DetectGameLanguage();
            bool isRussian = TTSManager.IsRussianLanguage;
            bool isChinese = TTSManager.IsChineseLanguage;

            // Draft copy of settings for Cancel / Apply workflow
            int draftGlobalVolume = TTSManager.GlobalVolume;
            int draftVolumeBoost = TTSManager.VolumeBoost;
            int draftBaseRate = TTSManager.BaseRate;
            bool draftEnableUniqueVoices = TTSManager.EnableUniqueVoices;
            bool draftEnableBotTTS = TTSManager.EnableBotTTS;
            bool draftEnableVoiceQueue = TTSManager.EnableVoiceQueue;
            bool draftEnableSuitMuffle = TTSManager.EnableSuitMuffle;
            bool draftEnableRoomMuffle = TTSManager.EnableRoomMuffle;
            bool draftEnableRadioFilter = TTSManager.EnableRadioFilter;
            bool draftForceRadioMode = TTSManager.ForceRadioMode;
            int draftRadioStaticIntensity = TTSManager.RadioStaticIntensity;
            int draftRadioEffectiveRange = TTSManager.RadioEffectiveRange;
            bool draftDebugLogging = TTSManager.DebugLogging;
            string draftTTSEngine = TTSManager.TTSEngine;
            int draftSampleRate = TTSManager.SampleRate;
            string draftVoiceName = TTSManager.VoiceName;
            int draftMySpeed = TTSManager.MySpeed;

            string iconAtlasPath = GetModPath(Path.Combine("Content", "UI", "BaroVoicesIcons_v2.png"));
            bool hasIcons = File.Exists(iconAtlasPath);

            RectTransform parentTransform = GUI.PauseMenu?.RectTransform;
            currentFrame = new GUIFrame(new RectTransform(new Vector2(0.70f, 0.78f), parentTransform, Anchor.Center), "GUIFrame");
            currentFrame.CanBeFocused = true;

            var outerLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.95f), currentFrame.RectTransform, Anchor.Center))
            {
                Stretch = false,
                RelativeSpacing = 0.015f
            };

            // Top Header Console Bar
            var headerRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.06f), outerLayout.RectTransform), isHorizontal: true)
            {
                Stretch = false,
                RelativeSpacing = 0.02f
            };

            string terminalTitle = TTSManager.GetLoc("BAROVOICES TTS // НАСТРОЙКИ МОДА", "BAROVOICES TTS // 模组设置", "BAROVOICES TTS // MOD SETTINGS");
            var titleBlock = new GUITextBlock(new RectTransform(new Vector2(0.55f, 1f), headerRow.RectTransform), terminalTitle, textAlignment: Alignment.CenterLeft)
            {
                TextColor = new Color(80, 225, 210)
            };

            string initPrefix = isRussian ? "● Сервер: " : (isChinese ? "● 服务器: " : "● Server: ");
            var headerStatus = new GUITextBlock(new RectTransform(new Vector2(0.45f, 1f), headerRow.RectTransform), initPrefix + TTSManager.ServerStatusText, textAlignment: Alignment.CenterRight);
            headerStatus.TextColor = TTSManager.IsServerRunning ? Color.LimeGreen : Color.Tomato;
            TTSManager.StatusLabelRef = headerStatus;

            // Main Split: Left Column (28%) & Right Column (72%)
            var bodySplit = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.92f), outerLayout.RectTransform), isHorizontal: true)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            // LEFT COLUMN
            var leftCol = new GUILayoutGroup(new RectTransform(new Vector2(0.28f, 1f), bodySplit.RectTransform))
            {
                Stretch = false,
                RelativeSpacing = 0.015f
            };

            // Mod Poster Card with proper scaling inside frame
            var posterCard = new GUIFrame(new RectTransform(new Vector2(1f, 0.36f), leftCol.RectTransform), style: "InnerFrame");
            try
            {
                var posterSprite = GetOrCreatePosterSprite(GetModPath("BaroVoices TTS.png"));
                if (posterSprite != null)
                {
                    var posterImg = new GUIImage(new RectTransform(new Vector2(0.94f, 0.94f), posterCard.RectTransform, Anchor.Center), posterSprite, scaleToFit: true);
                    posterImg.CanBeFocused = false;
                }
            }
            catch { }

            var authorLabel = new GUITextBlock(new RectTransform(new Vector2(1f, 0.04f), leftCol.RectTransform), "BaroVoices TTS v1.2.9 • by VORON", textAlignment: Alignment.Center)
            {
                TextColor = Color.Gold
            };

            // Left Info Card
            var leftInfoCard = new GUIFrame(new RectTransform(new Vector2(1f, 0.50f), leftCol.RectTransform), style: "InnerFrame");
            var leftInfoLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.92f, 0.92f), leftInfoCard.RectTransform, Anchor.Center))
            {
                Stretch = false,
                RelativeSpacing = 0.02f
            };

            string statusHead = TTSManager.GetLoc("ИНФОРМАЦИЯ", "系统信息", "INFORMATION");
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.12f), leftInfoLayout.RectTransform), statusHead, textAlignment: Alignment.CenterLeft)
            {
                TextColor = Color.White
            };

            string engineInfoText = TTSManager.GetLoc($"Движок: {draftTTSEngine.ToUpper()}", $"引擎：{draftTTSEngine.ToUpper()}", $"Engine: {draftTTSEngine.ToUpper()}");
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.12f), leftInfoLayout.RectTransform), engineInfoText, textAlignment: Alignment.CenterLeft)
            {
                TextColor = new Color(160, 220, 215)
            };

            var leftServerBtn = new GUIButton(new RectTransform(new Vector2(1f, 0.18f), leftInfoLayout.RectTransform), TTSManager.GetLoc("ЗАПУСТИТЬ СЕРВЕР", "启动服务器", "START SERVER"), Alignment.Center, "GUIButton");
            leftServerBtn.TextColor = Color.LightGreen;
            leftServerBtn.ToolTip = TTSManager.GetLoc("Запустить локальный сервер синтеза речи (start_server.bat).", "启动本地TTS语音服务器。", "Launch local TTS speech server (start_server.bat).");
            leftServerBtn.OnClicked = (b, ud) =>
            {
                if (StartServerProcess())
                {
                    leftServerBtn.Text = TTSManager.GetLoc("Запуск...", "正在启动...", "Starting...");
                    TTSManager.CheckServerStatusAsync();
                }
                else
                {
                    leftServerBtn.Text = TTSManager.GetLoc("Скрипт не найден!", "找不到脚本！", "Script not found!");
                }
                return true;
            };

            string configTip = TTSManager.GetLoc(
                "Конфиг: TTSModSettings.txt\n\nПри сбое Piper синтез автоматически переключается на Silero.",
                "配置：TTSModSettings.txt\n\nPiper合成失败时将自动无缝降级为Silero。",
                "Config: TTSModSettings.txt\n\nIf Piper fails, synthesis automatically falls back to Silero."
            );
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.50f), leftInfoLayout.RectTransform), configTip, textAlignment: Alignment.TopLeft, wrap: true)
            {
                TextColor = Color.LightSlateGray
            };

            // Left Links Row
            var leftLinks = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.07f), leftCol.RectTransform), isHorizontal: true)
            {
                Stretch = true,
                RelativeSpacing = 0.04f
            };

            var boostyBtn = new GUIButton(new RectTransform(new Vector2(0.48f, 1f), leftLinks.RectTransform), "Boosty", Alignment.Center, "GUIButton");
            boostyBtn.TextColor = Color.Gold;
            boostyBtn.ToolTip = TTSManager.GetLoc("Поддержать автора на Boosty", "在Boosty上支持作者", "Support author on Boosty");
            boostyBtn.OnClicked = (b, ud) =>
            {
                try { Process.Start(new ProcessStartInfo { FileName = "https://boosty.to/voron227", UseShellExecute = true }); } catch { }
                return true;
            };

            var githubBtn = new GUIButton(new RectTransform(new Vector2(0.48f, 1f), leftLinks.RectTransform), "GitHub", Alignment.Center, "GUIButton");
            githubBtn.TextColor = Color.LightCyan;
            githubBtn.ToolTip = TTSManager.GetLoc("Репозиторий проекта на GitHub", "访问GitHub源码仓库", "Visit GitHub repository");
            githubBtn.OnClicked = (b, ud) =>
            {
                try { Process.Start(new ProcessStartInfo { FileName = "https://github.com/VORON2272/BaroVoices-TTS", UseShellExecute = true }); } catch { }
                return true;
            };

            // RIGHT COLUMN
            var rightCol = new GUILayoutGroup(new RectTransform(new Vector2(0.72f, 1f), bodySplit.RectTransform))
            {
                Stretch = false,
                RelativeSpacing = 0.015f
            };

            // Top Tab Buttons
            var tabBar = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), rightCol.RectTransform), isHorizontal: true)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            tabButtons.Clear();

            // Right Central Card for Content
            var contentCard = new GUIFrame(new RectTransform(new Vector2(1f, 0.81f), rightCol.RectTransform), style: "InnerFrame");

            // Slider builder helper in Plag / Terminal style
            void AddSlider(GUILayoutGroup parent, string title, float curVal, float minVal, float maxVal, Func<float, string> format, Action<float> onMove, string tip = "", bool isBoost = false, float heightFrac = 0.18f)
            {
                var sGroup = new GUILayoutGroup(new RectTransform(new Vector2(1f, heightFrac), parent.RectTransform)) { RelativeSpacing = 0.02f };
                new GUITextBlock(new RectTransform(new Vector2(1f, 0.40f), sGroup.RectTransform), title, textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.LightGray
                };

                var row = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.55f), sGroup.RectTransform), isHorizontal: true) { RelativeSpacing = 0.03f };

                var sb = new GUIScrollBar(new RectTransform(new Vector2(0.72f, 1f), row.RectTransform), barSize: 0.08f, style: "GUISlider")
                {
                    BarScroll = Math.Max(0f, Math.Min(1f, (curVal - minVal) / (maxVal - minVal)))
                };
                if (!string.IsNullOrEmpty(tip)) sb.ToolTip = tip;

                var lbl = new GUITextBlock(new RectTransform(new Vector2(0.25f, 1f), row.RectTransform), format(curVal), textAlignment: Alignment.CenterRight);
                lbl.TextColor = (isBoost && curVal > 100f) ? new Color(255, 195, 60) : new Color(64, 210, 195);

                sb.OnMoved = (scrollbar, scroll) =>
                {
                    float calculated = minVal + scroll * (maxVal - minVal);
                    onMove(calculated);
                    lbl.Text = format(calculated);
                    lbl.TextColor = (isBoost && calculated > 100f) ? new Color(255, 195, 60) : new Color(64, 210, 195);
                    return true;
                };
            }

            Action renderActiveTab = null;

            // Tab 0: Gameplay / General Settings
            Action showGameplayTab = () =>
            {
                contentCard.ClearChildren();
                var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.95f), contentCard.RectTransform, Anchor.Center)) { RelativeSpacing = 0.04f };

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.08f), layout.RectTransform), TTSManager.GetLoc("ОСНОВНЫЕ НАСТРОЙКИ", "基础设置", "GENERAL SETTINGS"), textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.White
                };

                var box1 = new GUITickBox(new RectTransform(new Vector2(1f, 0.12f), layout.RectTransform), TTSManager.GetLoc("Авто-выбор голосов для экипажа", "为船员与玩家自动分配音色", "Auto-assign voices for crew"))
                {
                    Selected = draftEnableUniqueVoices,
                    ToolTip = TTSManager.GetLoc("Каждый бот и игрок получит подходящий уникальный голос.", "根据身份与性别为角色自动指派合适的声音。", "Assigns fitting random voices to crew members.")
                };
                box1.OnSelected = (tb) => { draftEnableUniqueVoices = tb.Selected; return true; };

                var box2 = new GUITickBox(new RectTransform(new Vector2(1f, 0.12f), layout.RectTransform), TTSManager.GetLoc("Озвучивать ботов (Bot TTS)", "启用机器人语音 (Bot TTS)", "Enable Bot TTS"))
                {
                    Selected = draftEnableBotTTS,
                    ToolTip = TTSManager.GetLoc("Синтезирует речь ботов экипажа и NPC при отправке команд и реплик.", "朗读AI船员与NPC发出的文字指令和对话。", "Synthesizes speech for AI bots and NPC dialogues.")
                };
                box2.OnSelected = (tb) => { draftEnableBotTTS = tb.Selected; return true; };

                var box3 = new GUITickBox(new RectTransform(new Vector2(1f, 0.12f), layout.RectTransform), TTSManager.GetLoc("Очередь сообщений (Anti-overlap)", "语音队列模式 (防重叠)", "Voice Queue (Anti-overlap)"))
                {
                    Selected = draftEnableVoiceQueue,
                    ToolTip = TTSManager.GetLoc("Фразы одного персонажа воспроизводятся по очереди, не перебивая друг друга.", "同一角色的语句按顺序排队播放，防止音频互相叠音刺耳。", "Sequential playback per character to prevent overlapping audio.")
                };
                box3.OnSelected = (tb) => { draftEnableVoiceQueue = tb.Selected; return true; };

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.35f), layout.RectTransform),
                    TTSManager.GetLoc(
                        "Подсказка: Данные настройки влияют на воспроизведение речи на вашей подлодке. Изменения сохраняются локально.",
                        "提示：此配置将应用于您潜艇上接收到的所有TTS语音。配置保存在本地。",
                        "Tip: These settings affect voice messages playback on your submarine. Changes are saved locally."
                    ),
                    textAlignment: Alignment.TopLeft, wrap: true)
                {
                    TextColor = Color.LightSlateGray
                };
            };

            // Current filter state for Tab 1
            string activeLangFilter = isRussian ? "ru" : (isChinese ? "zh" : "all");
            string activeEngineFilter = "all"; // "all", "silero", "piper"

            // Tab 1: My Voice
            Action showVoiceTab = null;
            showVoiceTab = () =>
            {
                contentCard.ClearChildren();
                var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.96f, 0.96f), contentCard.RectTransform, Anchor.Center)) { RelativeSpacing = 0.015f };

                // 1. Top row: Title + Current Selected Voice Info
                var topRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.06f), layout.RectTransform), isHorizontal: true);
                new GUITextBlock(new RectTransform(new Vector2(0.35f, 1f), topRow.RectTransform), TTSManager.GetLoc("МОЙ ГОЛОС", "我的声音", "MY VOICE"), textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.White
                };

                VoiceDef currentDef = TTSManager.AvailableVoiceDefs.Find(vd => vd.Id == draftVoiceName && vd.Engine == draftTTSEngine);
                if (currentDef == null)
                {
                    currentDef = TTSManager.AvailableVoiceDefs.Find(vd => vd.Id == draftVoiceName) 
                              ?? TTSManager.AvailableVoiceDefs.Find(vd => vd.Engine == draftTTSEngine) 
                              ?? TTSManager.AvailableVoiceDefs[0];
                }

                string currentInfoText = TTSManager.GetLoc("Выбран: ", "当前选择: ", "Selected: ") 
                    + $"{currentDef.GetName()} [{(currentDef.Engine == "piper" ? "Piper" : "Silero")}, {currentDef.Lang.ToUpper()}]";

                new GUITextBlock(new RectTransform(new Vector2(0.65f, 1f), topRow.RectTransform), currentInfoText, textAlignment: Alignment.CenterRight)
                {
                    TextColor = new Color(80, 225, 210)
                };

                // 2. Filter Row: Language Chips + Engine Chips
                var filterRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.065f), layout.RectTransform), isHorizontal: true) { RelativeSpacing = 0.01f };

                var langFilters = new (string key, string ru, string zh, string en)[]
                {
                    ("all", "Все", "全部", "All"),
                    ("ru", "RU", "俄语 (RU)", "RU"),
                    ("en", "EN", "英语 (EN)", "EN"),
                    ("zh", "ZH", "中文 (ZH)", "ZH")
                };

                foreach (var lf in langFilters)
                {
                    bool isSelected = activeLangFilter == lf.key;
                    var btn = new GUIButton(new RectTransform(new Vector2(0.095f, 1f), filterRow.RectTransform), TTSManager.GetLoc(lf.ru, lf.zh, lf.en), Alignment.Center, "GUIButton");
                    if (isSelected)
                    {
                        btn.Color = new Color(20, 80, 70);
                        btn.TextColor = Color.Turquoise;
                    }
                    else
                    {
                        btn.TextColor = Color.LightGray;
                    }
                    string k = lf.key;
                    btn.OnClicked = (b, ud) =>
                    {
                        activeLangFilter = k;
                        showVoiceTab();
                        return true;
                    };
                }

                // Spacer
                new GUIFrame(new RectTransform(new Vector2(0.03f, 1f), filterRow.RectTransform), style: null);

                var engFilters = new (string key, string ru, string zh, string en, float width)[]
                {
                    ("all", "Все движки", "全部引擎", "All Engines", 0.18f),
                    ("silero", "Silero", "Silero", "Silero", 0.14f),
                    ("piper", "Piper", "Piper", "Piper", 0.14f)
                };

                foreach (var ef in engFilters)
                {
                    bool isSelected = activeEngineFilter == ef.key;
                    var btn = new GUIButton(new RectTransform(new Vector2(ef.width, 1f), filterRow.RectTransform), TTSManager.GetLoc(ef.ru, ef.zh, ef.en), Alignment.Center, "GUIButton");
                    if (isSelected)
                    {
                        btn.Color = ef.key == "piper" ? new Color(20, 70, 90) : (ef.key == "silero" ? new Color(80, 60, 20) : new Color(40, 50, 60));
                        btn.TextColor = ef.key == "piper" ? Color.LightSkyBlue : (ef.key == "silero" ? Color.Orange : Color.Turquoise);
                    }
                    else
                    {
                        btn.TextColor = Color.LightGray;
                    }
                    string k = ef.key;
                    btn.OnClicked = (b, ud) =>
                    {
                        activeEngineFilter = k;
                        showVoiceTab();
                        return true;
                    };
                }

                // 3. Scrollable List of Voice Cards
                var listBox = new GUIListBox(new RectTransform(new Vector2(1f, 0.52f), layout.RectTransform));
                listBox.Spacing = (int)(4 * GUI.Scale);

                var displayedVoices = TTSManager.AvailableVoiceDefs.FindAll(vd =>
                {
                    if (activeLangFilter != "all" && vd.Lang != activeLangFilter) return false;
                    if (activeEngineFilter != "all" && vd.Engine != activeEngineFilter) return false;
                    return true;
                });

                if (displayedVoices.Count == 0)
                {
                    var emptyCard = new GUIFrame(new RectTransform(new Vector2(1f, 0.25f), listBox.Content.RectTransform), style: "InnerFrame");
                    emptyCard.Color = new Color(22, 26, 32);
                    new GUITextBlock(new RectTransform(Vector2.One, emptyCard.RectTransform), 
                        TTSManager.GetLoc("Нет доступных голосов для выбранных фильтров", "所选筛选条件下无可用音色", "No voices available for selected filters"),
                        textAlignment: Alignment.Center)
                    {
                        TextColor = Color.Gray
                    };
                }

                foreach (var vDef in displayedVoices)
                {
                    bool isCurrent = (draftVoiceName == vDef.Id && draftTTSEngine == vDef.Engine);

                    var rowCard = new GUIFrame(new RectTransform(new Vector2(1f, 0.20f), listBox.Content.RectTransform), style: "InnerFrame");
                    rowCard.Color = isCurrent ? new Color(18, 50, 42) : new Color(22, 26, 32);

                    var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.98f, 0.90f), rowCard.RectTransform, Anchor.Center), isHorizontal: true)
                    {
                        RelativeSpacing = 0.015f
                    };

                    string genderTag = vDef.Gender == "female" 
                        ? TTSManager.GetLoc("(Жен.)", "(女)", "(Fem)") 
                        : TTSManager.GetLoc("(Муж.)", "(男)", "(Masc)");
                    string selMark = isCurrent ? "● " : "   ";
                    string engineTag = vDef.Engine == "piper" ? "[Piper]" : "[Silero]";
                    string labelText = $"{selMark}{vDef.GetName()} {genderTag}  {engineTag} • {vDef.ModelTag}";

                    var selectBtn = new GUIButton(new RectTransform(new Vector2(0.85f, 1f), rowLayout.RectTransform), labelText, Alignment.CenterLeft, "GUIButton");
                    if (isCurrent)
                    {
                        selectBtn.Color = new Color(25, 90, 70);
                        selectBtn.TextColor = Color.White;
                    }
                    else
                    {
                        selectBtn.TextColor = Color.LightGray;
                    }

                    VoiceDef capturedDef = vDef;
                    selectBtn.OnClicked = (b, ud) =>
                    {
                        draftVoiceName = capturedDef.Id;
                        draftTTSEngine = capturedDef.Engine;
                        showVoiceTab();
                        return true;
                    };

                    var quickPrevBtn = new GUIButton(new RectTransform(new Vector2(0.12f, 1f), rowLayout.RectTransform), "", Alignment.Center, "GUIButton");
                    quickPrevBtn.ToolTip = TTSManager.GetLoc("Быстрое прослушивание этого голоса", "快速试听此音色", "Quickly preview this voice");

                    if (hasIcons)
                    {
                        try
                        {
                            var playSprite = GetOrCreatePlaySprite(iconAtlasPath);
                            if (playSprite != null)
                            {
                                var playImg = new GUIImage(new RectTransform(new Vector2(0.55f, 0.55f), quickPrevBtn.RectTransform, Anchor.Center), playSprite, scaleToFit: true)
                                {
                                    CanBeFocused = false
                                };
                                playImg.Color = vDef.Engine == "piper" ? new Color(130, 210, 255) : new Color(255, 185, 100);
                                playImg.HoverColor = Color.White;
                                playImg.SelectedColor = Color.White;
                            }
                        }
                        catch { }
                    }
                    else
                    {
                        quickPrevBtn.Text = ">";
                        quickPrevBtn.TextColor = vDef.Engine == "piper" ? Color.LightSkyBlue : Color.Orange;
                    }

                    quickPrevBtn.OnClicked = (b, ud) =>
                    {
                        string sample = capturedDef.Lang == "ru" 
                            ? "Внимание экипажу, проверка связи!" 
                            : (capturedDef.Lang == "zh" ? "全体船员注意，无线电测试！" : "Attention crew, comms check!");
                        TTSManager.PreviewVoice(sample, capturedDef.Id, draftMySpeed, capturedDef.Engine);
                        return true;
                    };
                }

                // 4. Speech Speed Slider
                AddSlider(layout, TTSManager.GetLoc("МОЯ СКОРОСТЬ РЕЧИ", "个人语速调节", "MY SPEECH SPEED"), draftMySpeed, -10f, 10f,
                    v => (v > 0 ? "+" : "") + ((int)v).ToString(),
                    v => draftMySpeed = (int)v,
                    TTSManager.GetLoc("Индивидуальная поправка скорости речи вашего персонажа.", "你个人的发音速度修饰符。", "Personal speaking speed modifier for your character."));

                // 5. Action Buttons (Radio Test & Sync)
                var voiceActions = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), layout.RectTransform), isHorizontal: true) { RelativeSpacing = 0.03f };

                var prevBtn = new GUIButton(new RectTransform(new Vector2(0.48f, 1f), voiceActions.RectTransform), TTSManager.GetLoc("> ТЕСТОВАЯ ФРАЗА (РАЦИЯ)", "> 测试对讲机发音", "> RADIO TEST PHRASE"), Alignment.Center, "GUIButton");
                prevBtn.ToolTip = TTSManager.GetLoc("Прослушать выбранный голос с эффектом рации", "试听当前所选音色的无线电效果", "Preview selected voice with radio effect");
                prevBtn.OnClicked = (b, ud) =>
                {
                    string sampleText = TTSManager.GetLoc("Внимание экипажу! Проверка связи, как слышно?", "全体船员注意！无线电通讯测试，收到请回答？", "Attention crew! Radio comms check, how do you copy?");
                    TTSManager.PreviewRadio(sampleText, draftVoiceName, draftMySpeed, draftTTSEngine, 0f, draftRadioStaticIntensity, 0f);
                    return true;
                };

                var syncBtn = new GUIButton(new RectTransform(new Vector2(0.48f, 1f), voiceActions.RectTransform), TTSManager.GetLoc("СИНХРОНИЗИРОВАТЬ", "同步给队友", "SYNC WITH CREW"), Alignment.Center, "GUIButton");
                syncBtn.TextColor = Color.LightGreen;
                syncBtn.OnClicked = (b, ud) =>
                {
                    if (Character.Controlled == null)
                    {
                        syncBtn.Text = TTSManager.GetLoc("ТОЛЬКО В ИГРЕ!", "只能在游戏内！", "IN-GAME ONLY!");
                        return true;
                    }
                    string v = string.IsNullOrEmpty(draftVoiceName) ? "baya" : draftVoiceName;
                    string luaCmd = $"if SendMyVoiceSettings then SendMyVoiceSettings({TTSManager.MyPitch}, {draftMySpeed}, \"{v}\", \"{draftTTSEngine}\") end";
                    try { LuaCsSetup.Instance?.Lua?.DoString(luaCmd); } catch { }
                    syncBtn.Text = TTSManager.GetLoc("СИНХРОНИЗИРОВАНО", "已同步", "SYNCED");
                    return true;
                };
            };

            // Tab 2: Crew Bot Voice Catalog
            Action showBotsTab = null;
            showBotsTab = () =>
            {
                contentCard.ClearChildren();
                var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.95f), contentCard.RectTransform, Anchor.Center)) { RelativeSpacing = 0.02f };

                // 1. Header
                var topRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.07f), layout.RectTransform), isHorizontal: true) { RelativeSpacing = 0.02f };
                new GUITextBlock(new RectTransform(new Vector2(0.60f, 1f), topRow.RectTransform), TTSManager.GetLoc("КАТАЛОГ ГОЛОСОВ БОТОВ (ЭКИПАЖ)", "AI船员音色目录", "CREW BOT VOICE CATALOG"), textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.White
                };

                // Fast action buttons in top row: Randomize Silero, Reset All
                var randSileroBtn = new GUIButton(new RectTransform(new Vector2(0.20f, 1f), topRow.RectTransform), TTSManager.GetLoc("СЛУЧАЙНЫЕ", "随机分配", "RANDOM SILERO"), Alignment.Center, "GUIButton");
                randSileroBtn.ToolTip = TTSManager.GetLoc("Назначить каждому боту случайный Silero голос по его полу", "根据性别为每名AI船员随机分配Silero音色", "Assign random Silero voice to each bot by gender");
                randSileroBtn.OnClicked = (b, ud) =>
                {
                    var crew = TTSManager.GetCrewBots();
                    var femaleSilero = new[] { "baya", "kseniya", "xenia" };
                    var maleSilero = new[] { "aidar", "eugene" };
                    var rnd = new Random();

                    var names = new HashSet<string>(TTSManager.BotVoices.Keys, StringComparer.OrdinalIgnoreCase);
                    foreach (var cb in crew) if (cb != null && !string.IsNullOrEmpty(cb.Name)) names.Add(cb.Name);

                    foreach (var name in names)
                    {
                        // Пропуск заблокированных ботов!
                        if (TTSManager.BotVoices.TryGetValue(name, out var exAssign) && exAssign != null && exAssign.IsLocked)
                        {
                            continue;
                        }

                        var cb = crew.Find(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                        bool isFem = cb != null ? TTSManager.IsFemaleCharacter(cb) : (TTSManager.BotVoices.TryGetValue(name, out var ex) && ex.VoiceId != null && (ex.VoiceId == "baya" || ex.VoiceId == "kseniya" || ex.VoiceId == "xenia"));
                        string chosenVoice = isFem ? femaleSilero[rnd.Next(femaleSilero.Length)] : maleSilero[rnd.Next(maleSilero.Length)];

                        TTSManager.BotVoices[name] = new BotVoiceAssignment
                        {
                            BotName = name,
                            VoiceId = chosenVoice,
                            Engine = "silero",
                            Speed = 0,
                            IsLocked = false
                        };
                    }
                    TTSManager.SaveBotVoices();
                    showBotsTab();
                    return true;
                };

                var resetAllBotsBtn = new GUIButton(new RectTransform(new Vector2(0.18f, 1f), topRow.RectTransform), TTSManager.GetLoc("СБРОСИТЬ", "恢复默认", "RESET ALL"), Alignment.Center, "GUIButton");
                resetAllBotsBtn.ToolTip = TTSManager.GetLoc("Сбросить все назначения ботов на автоматические", "将所有船员声音重置为自动默认分配", "Reset all bot assignments to automatic defaults");
                resetAllBotsBtn.TextColor = Color.Salmon;
                resetAllBotsBtn.OnClicked = (b, ud) =>
                {
                    var toRemove = new List<string>();
                    foreach (var kvp in TTSManager.BotVoices)
                    {
                        if (kvp.Value == null || !kvp.Value.IsLocked)
                        {
                            toRemove.Add(kvp.Key);
                        }
                    }
                    foreach (var k in toRemove)
                    {
                        TTSManager.BotVoices.Remove(k);
                    }
                    TTSManager.SaveBotVoices();
                    showBotsTab();
                    return true;
                };

                // Subtitle
                new GUITextBlock(new RectTransform(new Vector2(1f, 0.045f), layout.RectTransform), TTSManager.GetLoc("Индивидуальная настройка голоса каждого бота. По умолчанию боты используют Silero.", "为每个AI船员自定义独立音色。默认统一使用Silero语音引擎。", "Customize individual voice for each bot. By default, bots use Silero engine."), textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.Gray
                };

                // List of bots
                var botListBox = new GUIListBox(new RectTransform(new Vector2(1f, 0.72f), layout.RectTransform));
                botListBox.Spacing = (int)(4 * GUI.Scale);

                var currentCrewBots = TTSManager.GetCrewBots();
                var botNames = new List<string>();
                foreach (var cb in currentCrewBots)
                {
                    if (cb != null && !string.IsNullOrEmpty(cb.Name) && !botNames.Contains(cb.Name))
                    {
                        botNames.Add(cb.Name);
                    }
                }
                foreach (var k in TTSManager.BotVoices.Keys)
                {
                    if (!botNames.Contains(k))
                    {
                        botNames.Add(k);
                    }
                }

                if (botNames.Count == 0)
                {
                    var emptyFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.3f), botListBox.Content.RectTransform), style: "InnerFrame");
                    new GUITextBlock(new RectTransform(new Vector2(0.9f, 0.8f), emptyFrame.RectTransform, Anchor.Center), 
                        TTSManager.GetLoc("В текущем раунде не найдено ботов экипажа.\nВы можете добавить имя бота вручную в строке ниже.", "当前回合未发现AI船员。\n您可以在下方手动输入船员名字添加配置。", "No crew bots found in current round.\nYou can manually register a bot name in the field below."),
                        textAlignment: Alignment.Center)
                    {
                        TextColor = Color.LightGray
                    };
                }
                else
                {
                    var voiceList = TTSManager.AvailableVoiceDefs;
                    foreach (string bName in botNames)
                    {
                        string botName = bName;
                        var liveBot = currentCrewBots.Find(cb => cb.Name.Equals(botName, StringComparison.OrdinalIgnoreCase));
                        bool isFemale = liveBot != null 
                            ? TTSManager.IsFemaleCharacter(liveBot) 
                            : (TTSManager.BotVoices.TryGetValue(botName, out var exAssign) && (exAssign.VoiceId == "baya" || exAssign.VoiceId == "kseniya" || exAssign.VoiceId == "xenia"));

                        if (!TTSManager.BotVoices.TryGetValue(botName, out var assign) || assign == null)
                        {
                            assign = new BotVoiceAssignment
                            {
                                BotName = botName,
                                VoiceId = TTSManager.GetDeterministicBotVoice(botName, isFemale),
                                Engine = "silero",
                                Speed = 0
                            };
                        }

                        var botRow = new GUIFrame(new RectTransform(new Vector2(1f, 0.20f), botListBox.Content.RectTransform), style: "InnerFrame");
                        botRow.Color = liveBot != null ? new Color(20, 35, 38) : new Color(24, 26, 30);

                        var rowLayout = new GUILayoutGroup(new RectTransform(new Vector2(0.97f, 0.90f), botRow.RectTransform, Anchor.Center), isHorizontal: true)
                        {
                            RelativeSpacing = 0.012f
                        };

                        // Bot Name & Gender & Status
                        string genderTag = isFemale 
                            ? TTSManager.GetLoc("(Жен.)", "(女)", "(Fem)") 
                            : TTSManager.GetLoc("(Муж.)", "(男)", "(Masc)");
                        string statusTag = liveBot != null ? "● " : "○ ";
                        string botTitle = $"{statusTag}{botName} {genderTag}";

                        new GUITextBlock(new RectTransform(new Vector2(0.29f, 1f), rowLayout.RectTransform), botTitle, textAlignment: Alignment.CenterLeft)
                        {
                            TextColor = liveBot != null ? new Color(130, 230, 200) : Color.LightGray,
                            ToolTip = liveBot != null ? TTSManager.GetLoc("Активный бот на подлодке", "本局在线船员", "Active crew bot on submarine") : TTSManager.GetLoc("Сохраненный бот", "已保存配置", "Saved bot configuration")
                        };

                        // Stepper: < [ Voice Name ] >
                        var stepperGroup = new GUILayoutGroup(new RectTransform(new Vector2(0.42f, 1f), rowLayout.RectTransform), isHorizontal: true)
                        {
                            RelativeSpacing = 0.02f
                        };

                        int curIdx = voiceList.FindIndex(vd => vd.Id == assign.VoiceId && vd.Engine == assign.Engine);
                        if (curIdx < 0) curIdx = voiceList.FindIndex(vd => vd.Id == assign.VoiceId);
                        if (curIdx < 0) curIdx = 0;

                        var prevVoiceBtn = new GUIButton(new RectTransform(new Vector2(0.14f, 1f), stepperGroup.RectTransform), "<", Alignment.Center, "GUIButton");

                        VoiceDef currentDef = voiceList[curIdx];
                        string curVoiceName = currentDef.GetName();
                        string curEngineTag = currentDef.Engine == "piper" ? "Piper" : "Silero";
                        var voiceNameBtn = new GUIButton(new RectTransform(new Vector2(0.72f, 1f), stepperGroup.RectTransform), $"{curVoiceName} [{curEngineTag}]", Alignment.Center, "GUIButton");
                        voiceNameBtn.TextColor = currentDef.Engine == "piper" ? new Color(140, 220, 255) : new Color(255, 205, 120);

                        var nextVoiceBtn = new GUIButton(new RectTransform(new Vector2(0.14f, 1f), stepperGroup.RectTransform), ">", Alignment.Center, "GUIButton");

                        var capturedAssign = assign;
                        int capturedIdx = curIdx;

                        Action<int> updateVoiceAction = delta =>
                        {
                            capturedIdx = (capturedIdx + delta) % voiceList.Count;
                            if (capturedIdx < 0) capturedIdx += voiceList.Count;
                            var newDef = voiceList[capturedIdx];
                            capturedAssign.VoiceId = newDef.Id;
                            capturedAssign.Engine = newDef.Engine;
                            TTSManager.BotVoices[botName] = capturedAssign;
                            TTSManager.SaveBotVoices(); // Автосохранение при смене голоса

                            voiceNameBtn.Text = $"{newDef.GetName()} [{(newDef.Engine == "piper" ? "Piper" : "Silero")}]";
                            voiceNameBtn.TextColor = newDef.Engine == "piper" ? new Color(140, 220, 255) : new Color(255, 205, 120);
                        };

                        prevVoiceBtn.OnClicked = (b, ud) => { updateVoiceAction(-1); return true; };
                        nextVoiceBtn.OnClicked = (b, ud) => { updateVoiceAction(1); return true; };
                        voiceNameBtn.OnClicked = (b, ud) => { updateVoiceAction(1); return true; };

                        // Quick Preview Button [ ▶ ]
                        var prevBtn = new GUIButton(new RectTransform(new Vector2(0.08f, 1f), rowLayout.RectTransform), "", Alignment.Center, "GUIButton");
                        prevBtn.ToolTip = TTSManager.GetLoc("Прослушать голос этого бота", "试听此AI船员的声音", "Preview this bot's voice");

                        if (hasIcons)
                        {
                            try
                            {
                                var playSprite = GetOrCreatePlaySprite(iconAtlasPath);
                                if (playSprite != null)
                                {
                                    var playImg = new GUIImage(new RectTransform(new Vector2(0.55f, 0.55f), prevBtn.RectTransform, Anchor.Center), playSprite, scaleToFit: true)
                                    {
                                        CanBeFocused = false
                                    };
                                    playImg.Color = new Color(255, 205, 120);
                                    playImg.HoverColor = Color.White;
                                    playImg.SelectedColor = Color.White;
                                }
                            }
                            catch { }
                        }
                        else
                        {
                            prevBtn.Text = ">";
                            prevBtn.TextColor = Color.Orange;
                        }

                        prevBtn.OnClicked = (b, ud) =>
                        {
                            var curV = voiceList.Find(v => v.Id == capturedAssign.VoiceId && v.Engine == capturedAssign.Engine) ?? voiceList[capturedIdx];
                            string sample = curV.Lang == "ru"
                                ? $"{botName} на связи, указания приняты."
                                : (curV.Lang == "zh" ? $"{botName} 收到，等待指令。" : $"{botName} here, standing by.");
                            TTSManager.PreviewVoice(sample, curV.Id, capturedAssign.Speed, curV.Engine);
                            return true;
                        };

                        // Lock Button (Sprite icon with ASCII fallback)
                        var lockBtn = new GUIButton(new RectTransform(new Vector2(0.08f, 1f), rowLayout.RectTransform), "", Alignment.Center, "GUIButton");
                        lockBtn.ToolTip = capturedAssign.IsLocked
                            ? TTSManager.GetLoc("Голос зафиксирован (защищен от сброса и случайного изменения). Нажмите, чтобы разблокировать.", "音色已锁定（受保护不受重置影响）。点击解锁。", "Voice is locked (protected from reset). Click to unlock.")
                            : TTSManager.GetLoc("Голос не зафиксирован. Нажмите, чтобы закрепить голос за ботом.", "音色未锁定。点击锁定保护该船员音色。", "Voice is unlocked. Click to lock and protect this bot's voice.");

                        var lockSprite = hasIcons ? GetOrCreateLockSprite(iconAtlasPath, capturedAssign.IsLocked) : null;
                        if (lockSprite != null)
                        {
                            var lockImg = new GUIImage(new RectTransform(new Vector2(0.60f, 0.60f), lockBtn.RectTransform, Anchor.Center), lockSprite, scaleToFit: true)
                            {
                                CanBeFocused = false
                            };
                            lockImg.Color = capturedAssign.IsLocked ? new Color(255, 215, 0) : new Color(170, 185, 185);
                            lockImg.HoverColor = Color.White;
                            lockImg.SelectedColor = Color.White;
                        }
                        else
                        {
                            lockBtn.Text = capturedAssign.IsLocked ? "LOCK" : "OPEN";
                            lockBtn.TextColor = capturedAssign.IsLocked ? new Color(255, 215, 0) : Color.Gray;
                        }

                        lockBtn.OnClicked = (b, ud) =>
                        {
                            capturedAssign.IsLocked = !capturedAssign.IsLocked;
                            TTSManager.BotVoices[botName] = capturedAssign;
                            TTSManager.SaveBotVoices();
                            showBotsTab();
                            return true;
                        };

                        // Reset this bot button
                        var resetSingleBtn = new GUIButton(new RectTransform(new Vector2(0.07f, 1f), rowLayout.RectTransform), "X", Alignment.Center, "GUIButton");
                        resetSingleBtn.TextColor = Color.Salmon;
                        resetSingleBtn.ToolTip = TTSManager.GetLoc("Удалить или сбросить настройки этого бота", "重置或删除该船员配置", "Reset or remove this bot's config");
                        resetSingleBtn.OnClicked = (b, ud) =>
                        {
                            if (capturedAssign.IsLocked)
                            {
                                // Защита заблокированного бота от случайного сброса
                                return true;
                            }
                            TTSManager.BotVoices.Remove(botName);
                            TTSManager.SaveBotVoices();
                            showBotsTab();
                            return true;
                        };
                    }
                }

                // Manual Bot Add Bar at bottom of tab
                var manualAddRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), layout.RectTransform), isHorizontal: true)
                {
                    RelativeSpacing = 0.02f
                };

                var manualInput = new GUITextBox(new RectTransform(new Vector2(0.70f, 1f), manualAddRow.RectTransform), "")
                {
                    ToolTip = TTSManager.GetLoc("Введите имя бота для добавления в каталог", "输入AI船员名字以添加自定义配置", "Enter bot name to register in catalog")
                };

                var addBtn = new GUIButton(new RectTransform(new Vector2(0.28f, 1f), manualAddRow.RectTransform), TTSManager.GetLoc("+ ДОБАВИТЬ БОТА", "+ 添加船员", "+ ADD BOT"), Alignment.Center, "GUIButton");
                addBtn.TextColor = Color.Turquoise;
                addBtn.OnClicked = (b, ud) =>
                {
                    string newName = manualInput.Text?.Trim();
                    if (!string.IsNullOrEmpty(newName) && !TTSManager.BotVoices.ContainsKey(newName))
                    {
                        TTSManager.BotVoices[newName] = new BotVoiceAssignment
                        {
                            BotName = newName,
                            VoiceId = "aidar",
                            Engine = "silero",
                            Speed = 0
                        };
                        manualInput.Text = "";
                        showBotsTab();
                    }
                    return true;
                };
            };

            // Tab 3: Audio & Levels
            Action showAudioTab = () =>
            {
                contentCard.ClearChildren();
                var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.95f), contentCard.RectTransform, Anchor.Center)) { RelativeSpacing = 0.04f };

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.08f), layout.RectTransform), TTSManager.GetLoc("ГРОМКОСТЬ И ЗВУК", "音量与音频设置", "VOLUME & AUDIO"), textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.White
                };

                AddSlider(layout, TTSManager.GetLoc("ОБЩАЯ ГРОМКОСТЬ", "全局音量", "GLOBAL VOLUME"), draftGlobalVolume, 0f, 100f,
                    v => ((int)v) + "%",
                    v => draftGlobalVolume = (int)v,
                    TTSManager.GetLoc("Общая громкость мода. 100% = нормальная громкость Barotrauma.", "模组的主音量。100% 为默认标准。", "Master TTS volume. 100% = standard game audio level."));

                AddSlider(layout, TTSManager.GetLoc("УСИЛЕНИЕ (VOLUME BOOST)", "音量增益 (BOOST)", "VOLUME BOOST"), draftVolumeBoost, 100f, 500f,
                    v => ((int)v) + "%",
                    v => draftVolumeBoost = (int)v,
                    TTSManager.GetLoc("Усиление звука до 500% (полезно, если голоса кажутся слишком тихими).", "将语音增益放大最多至500%（适合潜艇环境嘈杂时）。", "Audio boost up to 500% (useful for loud submarine ambient)."),
                    isBoost: true);

                AddSlider(layout, TTSManager.GetLoc("БАЗОВАЯ СКОРОСТЬ РЕЧИ", "基础语速", "BASE SPEECH SPEED"), draftBaseRate, -10f, 10f,
                    v => (v > 0 ? "+" : "") + ((int)v).ToString(),
                    v => draftBaseRate = (int)v,
                    TTSManager.GetLoc("Базовая скорость речи для всех персонажей. 0 = стандарт.", "所有角色的全局基准语速。0 为正常值。", "Base speaking speed for all characters. 0 = default."));
            };

            // Tab 3: Radio & Suits
            Action showRadioTab = () =>
            {
                contentCard.ClearChildren();
                var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.96f), contentCard.RectTransform, Anchor.Center)) { RelativeSpacing = 0.012f };

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.055f), layout.RectTransform), TTSManager.GetLoc("РАЦИЯ И СКАФАНДРЫ", "对讲机与潜水服", "RADIO & SUITS"), textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.White
                };

                var radioBox = new GUITickBox(new RectTransform(new Vector2(1f, 0.075f), layout.RectTransform), TTSManager.GetLoc("Эффект рации", "启用无线电对讲机滤波音效", "Radio Filter"))
                {
                    Selected = draftEnableRadioFilter,
                    ToolTip = TTSManager.GetLoc("Добавляет эффект рации и динамические помехи, когда теряется сигнал.", "应用无线电滤波音效，并在信号衰减时产生动态杂音。", "Applies radio bandpass filter and dynamic static when signal degrades.")
                };
                radioBox.OnSelected = (tb) => { draftEnableRadioFilter = tb.Selected; return true; };

                var forceRadioBox = new GUITickBox(new RectTransform(new Vector2(1f, 0.075f), layout.RectTransform), TTSManager.GetLoc("Все голоса по рации (синхронно с текстом)", "所有语音通过无线电播放 (与聊天乱码同步)", "Play all voices over radio (synced with chat)"))
                {
                    Selected = draftForceRadioMode,
                    ToolTip = TTSManager.GetLoc("Переводит все фразы и чат в радиорежим: при потере связи и голос, и текст в чате теряются одинаково.", "将所有语音和聊天切换到无线电模式：信号变差时，语音和聊天文字都会同步失真。", "Routes all speech through radio and syncs chat text garbling with radio signal loss.")
                };
                forceRadioBox.OnSelected = (tb) => { draftForceRadioMode = tb.Selected; return true; };

                AddSlider(layout, TTSManager.GetLoc("ДАЛЬНОСТЬ РАЦИИ (СИНХР. ЧАТ + ГОЛОС)", "无线电有效距离 (同步文字与语音)", "RADIO RANGE LIMIT (SYNC CHAT + VOICE)"), draftRadioEffectiveRange, 0f, 8000f,
                    v => { int r = ((int)(v / 100f)) * 100; return r <= 0 ? TTSManager.GetLoc("Авто (Игра)", "自动 (原版)", "Auto (Vanilla)") : r.ToString(); },
                    v => draftRadioEffectiveRange = ((int)(v / 100f)) * 100,
                    TTSManager.GetLoc("0 = стандартная дальность игры. Задайте значение (напр. 1500-3000), чтобы помехи голоса и текста в чате появлялись прямо внутри подлодки.", "0 = 原版距离。设置较小数值（如 1500-3000）可在潜艇内就体验到同步的语音与文字干扰。", "0 = Vanilla distance. Set lower (e.g. 1500-3000) to make both radio chat text and voice break up dynamically inside the sub."),
                    heightFrac: 0.145f);

                AddSlider(layout, TTSManager.GetLoc("СИЛА ПОМЕХ РАЦИИ (STATIC)", "无线电杂音强度 (STATIC)", "RADIO STATIC INTENSITY"), draftRadioStaticIntensity, 0f, 200f,
                    v => ((int)v) + "%",
                    v => draftRadioStaticIntensity = (int)v,
                    TTSManager.GetLoc("Громкость и агрессивность помех, когда игра начинает ломать текст в чате (0% = тихо, 100% = стандарт, 200% = жёстко).", "仅在游戏聊天文字开始出现 '-' 乱码时生效的动态杂音倍率。", "Static/breakup intensity applied dynamically when in-game chat starts garbling (0% = off, 100% = standard, 200% = heavy)."),
                    heightFrac: 0.145f);

                var muffleBox = new GUITickBox(new RectTransform(new Vector2(1f, 0.075f), layout.RectTransform), TTSManager.GetLoc("Глушить в скафандрах и под водой", "潜水服/全密闭头盔/水下发闷音效", "Muffle in Suits / Underwater"))
                {
                    Selected = draftEnableSuitMuffle,
                    ToolTip = TTSManager.GetLoc("Приглушает локальный голос персонажа, если надет скафандр, закрытый шлем или он под водой (на рацию не действует).", "在水下或密闭潜水头盔内让本地语音发闷（不影响无线电）。", "Realistically muffles local speech inside closed helmets, suits, or underwater (does not affect radio).")
                };
                muffleBox.OnSelected = (tb) => { draftEnableSuitMuffle = tb.Selected; return true; };

                var roomMuffleBox = new GUITickBox(new RectTransform(new Vector2(1f, 0.075f), layout.RectTransform), TTSManager.GetLoc("Глушить голос за стенами (другие отсеки)", "隔墙/跨舱室发闷音效", "Muffle Through Walls / Other Rooms"))
                {
                    Selected = draftEnableRoomMuffle,
                    ToolTip = TTSManager.GetLoc("Приглушает локальный голос через стены и закрытые двери. Отключите, чтобы чётко слышать экипаж через переборки.", "当角色处于不同舱室且隔门关闭时发闷。关闭此项可隔墙清晰听见船员语音。", "Muffles local voices through walls and closed doors. Disable to clearly hear crew speaking from adjacent rooms.")
                };
                roomMuffleBox.OnSelected = (tb) => { draftEnableRoomMuffle = tb.Selected; return true; };

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.085f), layout.RectTransform),
                    TTSManager.GetLoc(
                        "Помехи работают в реальном времени: подойдите ближе — голос и связь сразу очистятся.",
                        "杂音现已支持实时动态更新：靠近说话者时声音会立即变清晰。",
                        "Static reacts in real time: move closer mid-sentence and the voice immediately clears up."
                    ),
                    textAlignment: Alignment.TopLeft, wrap: true)
                {
                    TextColor = Color.LightSlateGray
                };

                var testRadioStaticBtn = new GUIButton(new RectTransform(new Vector2(1f, 0.085f), layout.RectTransform),
                    TTSManager.GetLoc("> ТЕСТ ПОМЕХ РАЦИИ (ПОТЕРЯ СИГНАЛА)", "> 测试无线电失真杂音", "> TEST RADIO STATIC (SIGNAL LOSS)"), Alignment.Center, "GUIButton");
                testRadioStaticBtn.TextColor = Color.Orange;
                testRadioStaticBtn.OnClicked = (b, ud) =>
                {
                    string sampleText = TTSManager.GetLoc("Приём, реактор перегревается, прорываемся сквозь помехи!", "收到，反应堆过热，信号受到强烈干扰！", "Copy, reactor overheating, breaking up through heavy static!");
                    TTSManager.PreviewRadio(sampleText, draftVoiceName, draftMySpeed, draftTTSEngine, 2800f, draftRadioStaticIntensity, 0.72f);
                    return true;
                };
            };

            // Tab 4: Server & Engine
            Action showServerTab = () =>
            {
                TTSManager.DetectEnvironmentConflicts();
                contentCard.ClearChildren();
                var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.96f), contentCard.RectTransform, Anchor.Center)) { RelativeSpacing = 0.012f };

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.06f), layout.RectTransform), TTSManager.GetLoc("СЕРВЕР И ДИАГНОСТИКА", "服务器与诊断日志", "SERVER & DIAGNOSTICS"), textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.White
                };

                var serverStartBtn = new GUIButton(new RectTransform(new Vector2(1f, 0.10f), layout.RectTransform), TTSManager.GetLoc("ЗАПУСТИТЬ ЛОКАЛЬНЫЙ СЕРВЕР", "启动本地TTS服务器", "START LOCAL SERVER"), Alignment.Center, "GUIButton");
                serverStartBtn.TextColor = Color.LightGreen;
                serverStartBtn.ToolTip = TTSManager.GetLoc("Запустить локальный сервер синтеза речи (start_server.bat). Откроется окно консоли.", "在当前计算机上启动本地TTS服务器（控制台窗口）。", "Launch local TTS speech server (start_server.bat) in a console window.");
                serverStartBtn.OnClicked = (b, ud) =>
                {
                    if (StartServerProcess())
                    {
                        serverStartBtn.Text = TTSManager.GetLoc("Запуск сервера...", "正在启动...", "Starting server...");
                        TTSManager.CheckServerStatusAsync();
                    }
                    else
                    {
                        serverStartBtn.Text = TTSManager.GetLoc("Скрипт не найден!", "找不到脚本！", "Script not found!");
                    }
                    return true;
                };

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.04f), layout.RectTransform), TTSManager.GetLoc("ДВИЖОК СИНТЕЗА:", "语音合成引擎：", "TTS ENGINE:"), textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.LightGray
                };

                var engineDrop = new GUIDropDown(new RectTransform(new Vector2(1f, 0.095f), layout.RectTransform), "");
                engineDrop.AddItem(TTSManager.GetLoc("Piper (Реалистично, на CPU)", "Piper (逼真自然, CPU运算)", "Piper (Realistic, CPU-based)"), "piper");
                engineDrop.AddItem(TTSManager.GetLoc("Silero (Быстро, классика)", "Silero (经典极速, 轻量)", "Silero (Fast & Classic)"), "silero");
                engineDrop.SelectItem(draftTTSEngine);
                engineDrop.OnSelected = (guiComponent, obj) =>
                {
                    if (obj is string eng)
                    {
                        draftTTSEngine = eng;
                    }
                    return true;
                };

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.04f), layout.RectTransform), TTSManager.GetLoc("ЧАСТОТА ДИСКРЕТИЗАЦИИ:", "采样率清晰度：", "SAMPLE RATE:"), textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.LightGray
                };

                var rateDrop = new GUIDropDown(new RectTransform(new Vector2(1f, 0.095f), layout.RectTransform), "");
                rateDrop.AddItem(TTSManager.GetLoc("24000 Hz (Оптимально)", "24000 Hz (推荐标准)", "24000 Hz (Optimal)"), 24000);
                rateDrop.AddItem(TTSManager.GetLoc("48000 Hz (Высокое качество)", "48000 Hz (高清晰度)", "48000 Hz (High Quality)"), 48000);
                rateDrop.AddItem(TTSManager.GetLoc("8000 Hz (Рация / Lo-Fi)", "8000 Hz (复古电台)", "8000 Hz (Radio / Lo-Fi)"), 8000);
                rateDrop.SelectItem(draftSampleRate);
                rateDrop.OnSelected = (guiComponent, obj) =>
                {
                    if (obj is int r)
                    {
                        draftSampleRate = r;
                    }
                    return true;
                };

                var debugBox = new GUITickBox(new RectTransform(new Vector2(1f, 0.08f), layout.RectTransform), TTSManager.GetLoc("Подробное логирование (BaroVoices_TTS.log)", "启用详细调试日志 (BaroVoices_TTS.log)", "Verbose Debug Logging (BaroVoices_TTS.log)"))
                {
                    Selected = draftDebugLogging,
                    ToolTip = TTSManager.GetLoc("Записывает подробную отладку каждого запроса в файл BaroVoices_TTS.log (ошибки и конфликты пишутся всегда).", "将每次语音请求的详细调试信息写入 BaroVoices_TTS.log（报错和冲突始终自动记录）。", "Logs detailed TTS diagnostics to BaroVoices_TTS.log (errors and conflicts are always recorded).")
                };
                debugBox.OnSelected = (tb) => { draftDebugLogging = tb.Selected; return true; };

                var serverActionRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.095f), layout.RectTransform), isHorizontal: true) { RelativeSpacing = 0.02f };

                var pingBtn = new GUIButton(new RectTransform(new Vector2(0.49f, 1f), serverActionRow.RectTransform), TTSManager.GetLoc("ПРОВЕРИТЬ СЕРВЕР", "检测服务器状态", "PING TTS SERVER"), Alignment.Center, "GUIButton");
                pingBtn.OnClicked = (b, ud) =>
                {
                    TTSManager.CheckServerStatusAsync();
                    return true;
                };

                var openLogBtn = new GUIButton(new RectTransform(new Vector2(0.49f, 1f), serverActionRow.RectTransform), TTSManager.GetLoc("ОТКРЫТЬ ПАПКУ ЛОГОВ", "打开日志文件夹", "OPEN LOGS FOLDER"), Alignment.Center, "GUIButton");
                openLogBtn.TextColor = Color.LightCyan;
                openLogBtn.ToolTip = TTSManager.GetLoc("Открыть папку с файлом BaroVoices_TTS.log, чтобы отправить лог разработчику.", "打开包含 BaroVoices_TTS.log 的文件夹以便反馈排查问题。", "Open folder containing BaroVoices_TTS.log for bug reports.");
                openLogBtn.OnClicked = (b, ud) =>
                {
                    TTSManager.OpenLogsFolder();
                    return true;
                };

                string diagText;
                Color diagColor;
                if (TTSManager.ActiveConflicts.Count > 0)
                {
                    diagColor = Color.Orange;
                    diagText = string.Join("\n", TTSManager.ActiveConflicts);
                }
                else if (!TTSManager.IsServerRunning && !string.IsNullOrEmpty(TTSManager.ServerDiagnosticReason))
                {
                    diagColor = Color.LightSalmon;
                    diagText = TTSManager.GetLoc(
                        $"Статус сети: {TTSManager.ServerDiagnosticReason}\nЛог: {TTSManager.GetLogFilePath()}",
                        $"连接诊断: {TTSManager.ServerDiagnosticReason}\n日志路径: {TTSManager.GetLogFilePath()}",
                        $"Network diag: {TTSManager.ServerDiagnosticReason}\nLog: {TTSManager.GetLogFilePath()}"
                    );
                }
                else
                {
                    diagColor = Color.LightSlateGray;
                    diagText = TTSManager.GetLoc(
                        $"Конфликтов не обнаружено. Ошибки и события пишутся в лог:\n{TTSManager.GetLogFilePath()}",
                        $"未检测到模组或端口冲突。运行日志自动保存至：\n{TTSManager.GetLogFilePath()}",
                        $"No conflicts detected. Events and errors are saved to:\n{TTSManager.GetLogFilePath()}"
                    );
                }

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.22f), layout.RectTransform), diagText, textAlignment: Alignment.TopLeft, wrap: true)
                {
                    TextColor = diagColor
                };
            };

            // Tab 5: Author & License (GPL-3.0)
            Action showLicenseTab = () =>
            {
                contentCard.ClearChildren();
                var layout = new GUILayoutGroup(new RectTransform(new Vector2(0.95f, 0.95f), contentCard.RectTransform, Anchor.Center)) { RelativeSpacing = 0.02f };

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.08f), layout.RectTransform), TTSManager.GetLoc("АВТОР И ЛИЦЕНЗИЯ (GNU GPLv3)", "作者与开源协议 (GNU GPLv3)", "AUTHOR & LICENSE (GNU GPLv3)"), textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.Gold
                };

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.05f), layout.RectTransform), "BaroVoices TTS • Автор: VORON (VORON2272)", textAlignment: Alignment.CenterLeft)
                {
                    TextColor = Color.White
                };

                string licenseTerms = TTSManager.GetLoc(
                    "Данный мод является свободным ПО и распространяется на условиях лицензии GNU General Public License v3.0 (GPL-3.0).\n\n" +
                    "Обязательные требования лицензии GPL-3.0 при любых модификациях и форках:\n" +
                    "1. Сохранение авторства: Оригинальное имя автора (VORON) и данная страница лицензии НЕ подлежат удалению.\n" +
                    "2. Открытый исходный код: Любые производные версии и сборки обязаны распространяться исключительно с открытым исходным кодом под той же лицензией GNU GPLv3.\n" +
                    "3. Уведомление об изменениях: Все внесённые модификации кода должны быть задокументированы.\n\n" +
                    "Удаление информации об авторе или распространение закрытых сборок нарушает условия лицензии GNU GPLv3.",

                    "本模组为自由开源软件，基于 GNU General Public License v3.0 (GPL-3.0) 协议分发。\n\n" +
                    "所有分叉 (Fork) 与修改版本必须严格遵守以下 GPL-3.0 条款：\n" +
                    "1. 保留原作者署名：原作者 (VORON) 署名及本许可证页面严禁删除。\n" +
                    "2. 源码完全公开：任何衍生版本均必须以 GNU GPLv3 协议开源并提供全部源码。\n" +
                    "3. 标明修改：对原代码的所有改动必须明确记录。\n\n" +
                    "删除作者信息或闭源分发均属侵权违法行为。",

                    "This mod is free software distributed under the terms of the GNU General Public License v3.0 (GPL-3.0).\n\n" +
                    "Mandatory GPL-3.0 requirements for all forks, modifications, and modpacks:\n" +
                    "1. Author Attribution: Original author credit (VORON) and this license tab MUST NOT be removed.\n" +
                    "2. Open Source: Any derivative works must be distributed under the identical GNU GPLv3 license with full source code.\n" +
                    "3. Change Tracking: All code changes must be clearly documented.\n\n" +
                    "Removing author credits or closing the source code violates the GNU GPLv3 license."
                );

                new GUITextBlock(new RectTransform(new Vector2(1f, 0.58f), layout.RectTransform), licenseTerms, textAlignment: Alignment.TopLeft, wrap: true)
                {
                    TextColor = Color.LightSlateGray
                };

                var openLicenseBtn = new GUIButton(new RectTransform(new Vector2(1f, 0.14f), layout.RectTransform), TTSManager.GetLoc("ОТКРЫТЬ ФАЙЛ ЛИЦЕНЗИИ (LICENSE)", "打开模组许可证文件 (LICENSE)", "OPEN LICENSE FILE (LICENSE)"), Alignment.Center, "GUIButton");
                openLicenseBtn.TextColor = Color.Gold;
                openLicenseBtn.ToolTip = TTSManager.GetLoc("Открыть файл LICENSE из папки мода.", "在文本编辑器中打开模组文件夹内的LICENSE文件。", "Open LICENSE file from mod directory.");
                openLicenseBtn.OnClicked = (b, ud) =>
                {
                    try
                    {
                        string licensePath = GetModPath("LICENSE");
                        if (File.Exists(licensePath))
                        {
                            string fullPath = Path.GetFullPath(licensePath);
                            int p = (int)Environment.OSVersion.Platform;
                            bool isUnix = (p == 4) || (p == 6) || (p == 128);
                            if (isUnix)
                            {
                                Process.Start(new ProcessStartInfo
                                {
                                    FileName = "xdg-open",
                                    Arguments = $"\"{fullPath}\"",
                                    UseShellExecute = false
                                });
                            }
                            else
                            {
                                Process.Start(new ProcessStartInfo
                                {
                                    FileName = "notepad.exe",
                                    Arguments = $"\"{fullPath}\"",
                                    UseShellExecute = true
                                });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        TTSManager.Log("[BaroVoices TTS] Failed to open license: " + ex.Message);
                    }
                    return true;
                };
            };

            renderActiveTab = () =>
            {
                switch (activeTab)
                {
                    case 0: showGameplayTab(); break;
                    case 1: showVoiceTab(); break;
                    case 2: showBotsTab(); break;
                    case 3: showAudioTab(); break;
                    case 4: showRadioTab(); break;
                    case 5: showServerTab(); break;
                    case 6: showLicenseTab(); break;
                    default: showGameplayTab(); break;
                }
            };

            // Custom Tab Icons creation helper
            void CreateTabBtn(int index, string tip, Rectangle srcRect, Action onSelect)
            {
                var tabBtn = new GUIButton(new RectTransform(new Vector2(1f / 7.5f, 1f), tabBar.RectTransform), "", Alignment.Center, "GUITabButton");
                tabBtn.ToolTip = tip;

                if (hasIcons)
                {
                    try
                    {
                        var sprite = GetOrCreateTabSprite(index, iconAtlasPath, srcRect);
                        if (sprite != null)
                        {
                            var iconImg = new GUIImage(new RectTransform(new Vector2(0.65f, 0.65f), tabBtn.RectTransform, Anchor.Center), sprite, scaleToFit: true);
                            iconImg.Color = new Color(180, 230, 220, 255);
                            iconImg.HoverColor = new Color(240, 255, 250, 255);
                            iconImg.SelectedColor = Color.White;
                        }
                    }
                    catch { }
                }

                tabBtn.OnClicked = (b, ud) =>
                {
                    activeTab = index;
                    for (int i = 0; i < tabButtons.Count; i++)
                    {
                        if (tabButtons[i] != null) tabButtons[i].Selected = (i == activeTab);
                    }
                    renderActiveTab();
                    return true;
                };

                tabButtons.Add(tabBtn);
            }

            tabBar.RelativeSpacing = 0.01f;

            CreateTabBtn(0, TTSManager.GetLoc("Основные настройки", "基础设置", "General Settings"), new Rectangle(0, 0, 64, 64), showGameplayTab);
            CreateTabBtn(1, TTSManager.GetLoc("Мой голос", "我的声音", "My Voice"), new Rectangle(64, 0, 64, 64), showVoiceTab);
            CreateTabBtn(2, TTSManager.GetLoc("Голоса ботов (Экипаж)", "AI船员音色目录", "Bot Voices (Crew)"), new Rectangle(448, 0, 64, 64), showBotsTab);
            CreateTabBtn(3, TTSManager.GetLoc("Громкость и звук", "音量与音频", "Volume & Audio"), new Rectangle(128, 0, 64, 64), showAudioTab);
            CreateTabBtn(4, TTSManager.GetLoc("Рация и скафандры", "对讲机与潜水服", "Radio & Suits"), new Rectangle(192, 0, 64, 64), showRadioTab);
            CreateTabBtn(5, TTSManager.GetLoc("Сервер и движок", "服务器与引擎", "Server & Engine"), new Rectangle(256, 0, 64, 64), showServerTab);
            CreateTabBtn(6, TTSManager.GetLoc("Автор и лицензия (GPLv3)", "作者与许可证 (GPLv3)", "Author & License (GPLv3)"), new Rectangle(320, 0, 64, 64), showLicenseTab);

            for (int i = 0; i < tabButtons.Count; i++)
            {
                if (tabButtons[i] != null) tabButtons[i].Selected = (i == activeTab);
            }

            // Bottom Action Bar: Cancel, Reset Defaults, Apply
            var bottomBar = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.08f), rightCol.RectTransform), isHorizontal: true)
            {
                Stretch = true,
                RelativeSpacing = 0.02f
            };

            var cancelBtn = new GUIButton(new RectTransform(new Vector2(0.32f, 1f), bottomBar.RectTransform), TTSManager.GetLoc("ОТМЕНА", "取消", "CANCEL"), Alignment.Center, "GUIButton");
            cancelBtn.TextColor = Color.Salmon;
            cancelBtn.OnClicked = (b, ud) =>
            {
                CloseMenu();
                return true;
            };

            var resetBtn = new GUIButton(new RectTransform(new Vector2(0.32f, 1f), bottomBar.RectTransform), TTSManager.GetLoc("ПО УМОЛЧАНИЮ", "恢复默认", "DEFAULTS"), Alignment.Center, "GUIButton");
            resetBtn.OnClicked = (b, ud) =>
            {
                draftGlobalVolume = 100;
                draftVolumeBoost = 100;
                draftBaseRate = 0;
                draftEnableUniqueVoices = true;
                draftEnableBotTTS = true;
                draftEnableVoiceQueue = true;
                draftEnableSuitMuffle = true;
                draftEnableRoomMuffle = true;
                draftEnableRadioFilter = true;
                draftForceRadioMode = false;
                draftRadioStaticIntensity = 100;
                draftRadioEffectiveRange = 0;
                draftDebugLogging = false;
                draftTTSEngine = "silero";
                draftSampleRate = 24000;
                draftMySpeed = 0;
                renderActiveTab();
                return true;
            };

            var applyBtn = new GUIButton(new RectTransform(new Vector2(0.32f, 1f), bottomBar.RectTransform), TTSManager.GetLoc("ПРИМЕНИТЬ", "应用设置", "APPLY"), Alignment.Center, "GUIButton");
            applyBtn.TextColor = Color.LightGreen;
            applyBtn.OnClicked = (b, ud) =>
            {
                try
                {
                    TTSManager.GlobalVolume = draftGlobalVolume;
                    TTSManager.VolumeBoost = draftVolumeBoost;
                    TTSManager.BaseRate = draftBaseRate;
                    TTSManager.EnableUniqueVoices = draftEnableUniqueVoices;
                    TTSManager.EnableBotTTS = draftEnableBotTTS;
                    TTSManager.EnableVoiceQueue = draftEnableVoiceQueue;
                    TTSManager.EnableSuitMuffle = draftEnableSuitMuffle;
                    TTSManager.EnableRoomMuffle = draftEnableRoomMuffle;
                    TTSManager.EnableRadioFilter = draftEnableRadioFilter;
                    TTSManager.ForceRadioMode = draftForceRadioMode;
                    TTSManager.RadioStaticIntensity = draftRadioStaticIntensity;
                    TTSManager.RadioEffectiveRange = draftRadioEffectiveRange;
                    TTSManager.DebugLogging = draftDebugLogging;
                    TTSManager.TTSEngine = draftTTSEngine;
                    TTSManager.SampleRate = draftSampleRate;
                    TTSManager.VoiceName = draftVoiceName;
                    TTSManager.MySpeed = draftMySpeed;
                    TTSManager.SaveSettings();
                    TTSManager.SaveBotVoices();

                    if (Character.Controlled != null)
                    {
                        string v = string.IsNullOrEmpty(TTSManager.VoiceName) ? "baya" : TTSManager.VoiceName;
                        string luaCmd = $"if SendMyVoiceSettings then SendMyVoiceSettings({TTSManager.MyPitch}, {TTSManager.MySpeed}, \"{v}\", \"{TTSManager.TTSEngine}\") end";
                        try { LuaCsSetup.Instance?.Lua?.DoString(luaCmd); } catch { }
                    }

                    try
                    {
                        string appliedNotice = TTSManager.GetLoc(
                            "[BaroVoices TTS] Настройки успешно применены.",
                            "[BaroVoices TTS] 设置已保存并成功应用。",
                            "[BaroVoices TTS] Settings successfully applied."
                        );
                        GUI.AddMessage(appliedNotice, Color.LightGreen, 3.5f);
                    }
                    catch { }

                    CloseMenu();
                }
                catch (Exception ex)
                {
                    LuaCsLogger.LogError("[BaroVoices TTS] Apply Error: " + ex.Message);
                }
                return true;
            };

            // Initial render
            renderActiveTab();

            TTSManager.CheckServerStatusAsync();
            TTSManager.Log("[BaroVoices TTS] ToggleMenu: Vocal Terminal successfully initialized!");
        }
        catch (Exception ex)
        {
            LuaCsLogger.LogError("[BaroVoices TTS] ToggleMenu Error: " + ex.ToString());
            CloseMenu();
        }
    }
}
