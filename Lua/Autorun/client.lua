if SERVER then return end

print("[TTS Mod] Initialized Client TTS script.")

local CustomVoices = {}
local lastSentCharId = 0
local syncTimer = 0

local function ClearSyncedVoice(charId)
    if not charId or charId == 0 then return end
    CustomVoices[charId] = nil

    if Game.Client then
        local msg = Networking.Start("TTS_VOICE_SYNC")
        msg.WriteUInt16(charId)
        msg.WriteInt16(0)
        msg.WriteInt16(0)
        msg.WriteString("")
        msg.WriteString("")
        Networking.Send(msg)
    end
end

Networking.Receive("TTS_VOICE_SYNC", function(msg)
    local charId = msg.ReadUInt16()
    local pitch = msg.ReadInt16()
    local speed = msg.ReadInt16()
    local voiceName = msg.ReadString()
    local engineName = msg.ReadString()
    if not voiceName or voiceName == "" then
        CustomVoices[charId] = nil
    else
        CustomVoices[charId] = {pitch = pitch, speed = speed, voice = voiceName, engine = engineName}
    end
end)

_G.SendMyVoiceSettings = function(pitch, speed, voice, engine)
    -- In Singleplayer, C# TTSManager.Speak resolves player and crew bot voices directly without CustomVoices overrides
    if not Game.Client then
        CustomVoices = {}
        lastSentCharId = 0
        return
    end
    if not Character.Controlled then return end

    local newCharId = Character.Controlled.ID
    if lastSentCharId ~= 0 and lastSentCharId ~= newCharId then
        ClearSyncedVoice(lastSentCharId)
    end
    lastSentCharId = newCharId

    -- Set locally too
    CustomVoices[newCharId] = {pitch = pitch, speed = speed, voice = voice, engine = engine}
    
    local msg = Networking.Start("TTS_VOICE_SYNC")
    msg.WriteUInt16(newCharId)
    msg.WriteInt16(pitch)
    msg.WriteInt16(speed)
    msg.WriteString(voice)
    msg.WriteString(engine)
    Networking.Send(msg)
end

local ttsManager = TTSManager
if not ttsManager then
    if LuaUserData and LuaUserData.CreateStatic then
        local success, result = pcall(LuaUserData.CreateStatic, "TTSManager")
        if success then ttsManager = result end
    elseif Reflection then
        local success, result = pcall(Reflection.GetType, "TTSManager")
        if success then ttsManager = result end
    end
end

if not ttsManager then
    print("[TTS Mod] Error: Could not load TTSManager C# class!")
    return
end

Hook.Patch("Barotrauma.ChatBox", "AddMessage", function(instance, ptable)
    local chatMsg = ptable["message"]
    if not chatMsg then return end
    
    local text = chatMsg.TranslatedText
    if not text or text == "" then
        text = chatMsg.Text
    end
    local character = chatMsg.SenderCharacter
    if not character and chatMsg.Sender and LuaUserData and LuaUserData.IsTargetType and LuaUserData.IsTargetType(chatMsg.Sender, "Barotrauma.Character") then
        character = chatMsg.Sender
    end
    
    if not text or text == "" then return end
    
    -- Exclude lobby chat
    if not Game.RoundStarted then return end
    
    -- Exclude commands starting with / or !
    if string.sub(text, 1, 1) == "/" or string.sub(text, 1, 1) == "!" then return end
    
    -- Exclude system messages without a character sender
    if not character then return end
    
    -- Exclude mod announcements and system messages
    if string.find(text, "BaroVoices") or string.sub(text, 1, 4) == "[TTS" then return end
    
    local msgTypeMap = {
        ["0"] = "Default",
        ["1"] = "Error",
        ["2"] = "Dead",
        ["3"] = "Server",
        ["4"] = "Radio",
        ["5"] = "Private",
        ["6"] = "Console",
        ["7"] = "MessageBox",
        ["8"] = "Order",
        ["9"] = "ServerLog",
        ["10"] = "ServerMessageBox",
        ["11"] = "ServerMessageBoxInGame",
        ["12"] = "Team",
        ["13"] = "BlockedBySpamFilter"
    }
    local rawTypeStr = tostring(chatMsg.Type)
    local msgTypeStr = msgTypeMap[rawTypeStr] or rawTypeStr
    if msgTypeStr == "Server" or msgTypeStr == "MessageBox" or msgTypeStr == "Console" or msgTypeStr == "ServerMessageBox" or msgTypeStr == "ServerMessageBoxInGame" or msgTypeStr == "Error" or msgTypeStr == "Dead" or msgTypeStr == "ServerLog" or msgTypeStr == "BlockedBySpamFilter" then return end
    
    if character and character.IsBot then
        CustomVoices[character.ID] = nil
        ttsManager.Speak(character, text, msgTypeStr)
    elseif character and CustomVoices[character.ID] then
        if ttsManager.SpeakWithCustom then
            ttsManager.SpeakWithCustom(character, text, CustomVoices[character.ID].voice or "baya", CustomVoices[character.ID].speed, msgTypeStr, CustomVoices[character.ID].engine or "")
        else
            ttsManager.Speak(character, text, msgTypeStr)
        end
    else
        ttsManager.Speak(character, text, msgTypeStr)
    end
end, Hook.HookMethodType.After)

print("[TTS Mod] Client TTS script loaded. SAPI Direct Playback enabled.")

Hook.Add("think", "TTSModThink", function()
    if ttsManager and ttsManager.Update then
        ttsManager.Update()
    end
    
    if Game.Client and Timer.GetTime() > syncTimer then
        syncTimer = Timer.GetTime() + 1.0
        if Character.Controlled then
            if Character.Controlled.ID ~= lastSentCharId then
                if ttsManager then
                    _G.SendMyVoiceSettings(ttsManager.MyPitch, ttsManager.MySpeed, ttsManager.VoiceName, ttsManager.TTSEngine)
                end
            end
        elseif lastSentCharId ~= 0 then
            ClearSyncedVoice(lastSentCharId)
            lastSentCharId = 0
        end
    end
end)

Hook.Add("roundStart", "TTSModRoundStart", function()
    CustomVoices = {}
    lastSentCharId = 0
    if Game.Client then
        local reqMsg = Networking.Start("TTS_REQUEST_SYNC")
        Networking.Send(reqMsg)
    end
end)

-- Request cache from server now that we are fully loaded
if Game.Client then
    local reqMsg = Networking.Start("TTS_REQUEST_SYNC")
    Networking.Send(reqMsg)
end
