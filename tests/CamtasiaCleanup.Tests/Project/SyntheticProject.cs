using System.Text.Json.Nodes;

namespace CamtasiaCleanup.Tests.Project;

/// <summary>Builds small Camtasia-shaped projects (as JSON text) for tests that must not depend on real recordings.</summary>
internal static class SyntheticProject
{
    /// <param name="segments">(start, duration, sourceStart) in frames, contiguous.</param>
    public static string Stitched(
        (int start, int duration, int src)[] segments,
        int mediaStart,
        int mediaDuration,
        (int time, double value)[]? volume = null,
        string recording = @"C:\\Rec\\clip.trec",
        int sourceFrames = 3000,
        int audioSamples = 3000 * 1470)
    {
        int nextId = 10;
        string segJson = string.Join(",", segments.Select(s =>
        {
            int u = nextId++, v = nextId++, a = nextId++;
            return $$"""
              { "id": {{u}}, "_type": "UnifiedMedia",
                "video": { "id": {{v}}, "_type": "ScreenVMFile", "src": 1, "trackNumber": 0, "attributes": { "ident": "clip" },
                           "parameters": {}, "effects": [], "start": {{s.start}}, "duration": {{s.duration}}, "mediaStart": {{s.src}}, "mediaDuration": {{s.duration}}, "scalar": 1, "animationTracks": {} },
                "audio": { "id": {{a}}, "_type": "AMFile", "src": 1, "trackNumber": 1, "attributes": { "ident": "", "gain": 1.0, "mixToMono": false },
                           "channelNumber": "0,1", "effects": [], "start": {{s.start}}, "duration": {{s.duration}}, "mediaStart": {{s.src}}, "mediaDuration": {{s.duration}}, "scalar": 1, "animationTracks": {} },
                "start": {{s.start}}, "duration": {{s.duration}}, "mediaStart": 0, "mediaDuration": {{sourceFrames}}, "scalar": 1,
                "metadata": { "AutoAppliedSmartFocus": "False", "clipSpeedAttribute": false } }
              """;
        }));

        string keys = string.Join(",", (volume ?? [(0, 1.0)]).Select(k =>
            $$"""{ "endTime": {{k.time}}, "time": {{k.time}}, "value": {{k.value.ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture)}}, "duration": 0 }"""));

        return $$"""
        {
          "title": "", "description": "", "author": "", "targetLoudness": -18.0, "shouldApplyLoudnessNormalization": true,
          "videoFormatFrameRate": 30, "audioFormatSampleRate": 44100, "width": 1920.0, "height": 1080.0, "version": "3.0", "editRate": 30,
          "authoringClientName": { "name": "Camtasia", "platform": "Windows", "version": "19.0" },
          "sourceBin": [
            { "id": 1, "src": "{{recording}}", "rect": [0,0,1920,1080], "lastMod": "20260101T000000",
              "sourceTracks": [
                { "range": [0, {{sourceFrames}}], "type": 0, "editRate": 30, "trackRect": [0,0,1920,1080], "sampleRate": 25, "bitDepth": 0, "numChannels": 0, "integratedLUFS": 100.0, "peakLevel": -1.0, "metaData": "" },
                { "range": [0, {{audioSamples}}], "type": 2, "editRate": 44100, "trackRect": [0,0,0,0], "sampleRate": 44100, "bitDepth": 16, "numChannels": 2, "integratedLUFS": -23.0, "peakLevel": 0.5, "metaData": "" } ] } ],
          "timeline": {
            "id": 2,
            "sceneTrack": { "scenes": [ { "duration": {{(mediaDuration / 30.0).ToString("R", System.Globalization.CultureInfo.InvariantCulture)}}, "title": "", "type": "",
              "csml": { "tracks": [
                { "trackIndex": 0, "medias": [
                  { "id": 3, "_type": "StitchedMedia", "minMediaStart": 0, "attributes": { "ident": "clip", "gain": 1.0, "mixToMono": false },
                    "parameters": { "volume": { "type": "double", "keyframes": [ {{keys}} ] }, "cursorOpacity": 1.0, "cursorScale": 1.0 },
                    "medias": [ {{segJson}} ],
                    "effects": [], "start": 0, "duration": {{mediaDuration}}, "mediaStart": {{mediaStart}}, "mediaDuration": {{mediaDuration}}, "scalar": 1,
                    "metadata": { "AutoAppliedSmartFocus": "False", "clipSpeedAttribute": false }, "animationTracks": {} } ] },
                { "trackIndex": 1, "medias": [] } ] } } ] },
            "trackAttributes": [
              { "ident": "", "audioMuted": false, "videoHidden": false, "magnetic": false, "metadata": { "IsLocked": "False", "WinTrackHeight": "56" } },
              { "ident": "", "audioMuted": false, "videoHidden": false, "magnetic": false, "metadata": { "IsLocked": "False", "WinTrackHeight": "56" } } ],
            "backgroundColor": [0,0,0,255] },
          "metadata": { "Title": "synthetic" }
        }
        """;
    }

    public static JsonObject Parse(string json) => (JsonObject)JsonNode.Parse(json)!;
}
