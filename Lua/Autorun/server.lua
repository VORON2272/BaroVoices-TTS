if CLIENT then return end

print("[TTS Mod] Initialized Server TTS script.")

local VoiceCache = {}
local ClientChars = {}

local function BroadcastVoice(charId, pitch, speed, voiceName, engineName, excludeClient)
    local outMsg = Networking.Start("TTS_VOICE_SYNC")
    outMsg.WriteUInt16(charId)
    outMsg.WriteInt16(pitch)
    outMsg.WriteInt16(speed)
    outMsg.WriteString(voiceName or "")
    outMsg.WriteString(engineName or "")

    for c in Client.ClientList do
        if c ~= excludeClient then
            Networking.Send(outMsg, c.Connection)
        end
    end
end

Networking.Receive("TTS_VOICE_SYNC", function(msg, senderClient)
    local charId = msg.ReadUInt16()
    local pitch = msg.ReadInt16()
    local speed = msg.ReadInt16()
    local voiceName = msg.ReadString()
    local engineName = msg.ReadString()

    if not voiceName or voiceName == "" then
        VoiceCache[charId] = nil
        if ClientChars[senderClient] == charId then
            ClientChars[senderClient] = nil
        end
        BroadcastVoice(charId, 0, 0, "", "", senderClient)
        return
    end

    local oldId = ClientChars[senderClient]
    if oldId and oldId ~= charId then
        VoiceCache[oldId] = nil
        BroadcastVoice(oldId, 0, 0, "", "", senderClient)
    end

    ClientChars[senderClient] = charId
    VoiceCache[charId] = {pitch = pitch, speed = speed, voiceName = voiceName, engine = engineName}
    BroadcastVoice(charId, pitch, speed, voiceName, engineName, senderClient)
end)

Networking.Receive("TTS_REQUEST_SYNC", function(msg, senderClient)
    for charId, data in pairs(VoiceCache) do
        local outMsg = Networking.Start("TTS_VOICE_SYNC")
        outMsg.WriteUInt16(charId)
        outMsg.WriteInt16(data.pitch)
        outMsg.WriteInt16(data.speed)
        outMsg.WriteString(data.voiceName)
        outMsg.WriteString(data.engine or "silero")
        Networking.Send(outMsg, senderClient.Connection)
    end
end)

Hook.Add("client.disconnected", "TTS_ClientDisconnected", function(client)
    local oldId = ClientChars[client]
    if oldId then
        VoiceCache[oldId] = nil
        ClientChars[client] = nil
        BroadcastVoice(oldId, 0, 0, "", "", client)
    end
end)

Hook.Add("roundEnd", "TTS_ClearCache", function()
    VoiceCache = {}
    ClientChars = {}
end)
