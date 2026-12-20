using System.Collections.Generic;

namespace ArchSmarterCharrette.Data
{
    public class RenderSettings
    {
        public string OutputFolder { get; set; } = "";
        public string GeminiApiKey { get; set; } = "";
        public string ApiEndpoint { get; set; } = "v1beta";
        public string ModelName { get; set; } = "gemini-2.5-flash-image";
        public string PromptLibraryFolder { get; set; } = "";
        public string PromptLibraryFile { get; set; } = PromptLibraryManager.DefaultFileName;
        public List<string> AvailableModels { get; set; } = new List<string>
        {
            "gemini-2.5-flash-image",
            "gemini-3.1-flash-image",
            "gemini-3-pro-image",
            "gemini-3.1-flash-lite-image",
            "gemini-nano-banana-2.1",
            "gemini-nano-banana-3",
            "gpt-6.3-astra"
        };

        // -- OpenAI --
        // Models whose ID starts with "gpt-" are sent to OpenAI (see ImageProviders).
        public string OpenAiApiKey { get; set; } = "";
        // The GPT Image model the image_generation tool runs. Empty lets OpenAI pick.
        public string OpenAiImageModel { get; set; } = "gpt-image-2.5-sunburst";
        // low, medium, high, xhigh, max or auto. Empty omits it.
        public string OpenAiImageQuality { get; set; } = "high";
        public string ImageSize { get; set; } = "1K";
        public List<string> AvailableImageSizes { get; set; } = new List<string>
        {
            "512",
            "1K",
            "2K",
            "4K"
        };
        public string AspectRatio { get; set; } = "Default";
        public List<string> AvailableAspectRatios { get; set; } = new List<string>
        {
            "Default",
            "1:1",
            "3:2",
            "2:3",
            "4:3",
            "3:4",
            "16:9",
            "9:16",
            "21:9"
        };

        // Video settings (VideoModel, VideoResolution, VideoDuration, ...) are
        // deliberately NOT modelled here. The add-in has no UI for them, and a
        // property declared here would be written back from this object's stale
        // copy on every save, overwriting whatever the video tool had just set.
        // RenderSettingsManager round-trips them as unknown fields instead.
    }
}
