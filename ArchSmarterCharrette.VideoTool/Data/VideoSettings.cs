namespace ArchSmarterCharrette.VideoTool.Data
{
    /// <summary>
    /// Mirrors the video-related fields from the shared Charrette.json settings file.
    /// This class is deserialized from the same file that the Revit add-in uses,
    /// so property names must match exactly.
    /// </summary>
    public class VideoSettings
    {
        public string OutputFolder { get; set; } = "";
        public string VideoOutputFolder { get; set; } = "";
        public string GeminiApiKey { get; set; } = "";

        // -- Video generation settings (Google Veo) --

        // These are only the offline fallback for a fresh install. The real list
        // is discovered at startup from ListModels (see VideoModelCatalog) and
        // written back here, because Google retires model IDs on its own
        // schedule and a stale ID fails at generation time with a 404.
        //
        // The Veo IDs that used to be listed here were shut down on the Gemini
        // API on 2026-10-22 (Veo 3.0 / 2.0 went on 2026-06-30). On this API,
        // video generation is now Gemini Omni, which is reached through the
        // Interactions API rather than Veo's long-running predict method.
        public string VideoModel { get; set; } = "gemini-omni-1.2-flash";
        public List<string> AvailableVideoModels { get; set; } = new List<string>
        {
            "gemini-omni-1.2-flash",
            "gemini-omni-1.1-flash"
        };
        // Note the lowercase "4k": that is the spelling the Interactions API
        // accepts. Gemini Omni takes any whole second from 3 to 15.
        public string VideoResolution { get; set; } = "720p";
        public List<string> AvailableVideoResolutions { get; set; } = new List<string>
        {
            "360p",
            "720p",
            "1080p",
            "4k"
        };
        public int VideoDuration { get; set; } = 8;
        public List<int> AvailableVideoDurations { get; set; } =
            new List<int> { 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 };
    }
}
