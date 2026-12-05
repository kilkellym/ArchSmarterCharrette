using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace ArchSmarterCharrette.VideoTool.Data
{
    /// <summary>
    /// Generates video from a still image using Gemini Omni through the
    /// Interactions API (POST /v1beta/interactions).
    ///
    /// This replaces the previous Veo path. Veo was removed from the Gemini API
    /// (the 3.1 preview IDs were shut down on 2026-10-22), and its replacement
    /// works differently in two ways that matter here:
    ///
    ///   - Veo was a long-running operation: submit, then poll until done.
    ///     Interactions is synchronous — the POST blocks until the video is
    ///     finished, which takes roughly 15s for a short 360p clip and longer
    ///     at higher resolutions. Hence the generous HttpClient timeout.
    ///   - Veo returned a file handle to download. Interactions returns the MP4
    ///     inline as base64 inside the response's step list.
    ///
    /// Written against raw HTTP on purpose: the Google.GenAI SDK has no
    /// Interactions client as of 2.3.0 (Client exposes only Live, Models,
    /// Tunings, Caches, Batches, Operations, Files and Tokens).
    /// </summary>
    public static class OmniVideoClient
    {
        private const string InteractionsUrl =
            "https://generativelanguage.googleapis.com/v1beta/interactions";

        /// <summary>
        /// Generation is synchronous and slow, so this is deliberately long.
        /// A 15-second 4K clip takes far longer than a 3-second 360p one.
        /// </summary>
        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

        /// <summary>Resolutions the Interactions API accepts for video output.</summary>
        public static readonly List<string> SupportedResolutions =
            new List<string> { "360p", "720p", "1080p", "4k" };

        /// <summary>Aspect ratios the Interactions API accepts for video output.</summary>
        public static readonly List<string> SupportedAspectRatios =
            new List<string> { "16:9", "9:16" };

        public const int MinDurationSeconds = 3;
        public const int MaxDurationSeconds = 15;

        /// <summary>
        /// Fallback clip length when the saved duration is unusable. Longer
        /// clips cost proportionally more, so this stays at the previous Veo
        /// default rather than defaulting to the 15s maximum.
        /// </summary>
        public const int DefaultDurationSeconds = 8;

        /// <summary>
        /// Submits an image-to-video request and returns the finished MP4 bytes.
        /// Throws <see cref="InvalidOperationException"/> carrying the API's own
        /// error text when the request is rejected, so the UI can show something
        /// more useful than a status code.
        /// </summary>
        public static async Task<byte[]> GenerateAsync(
            string apiKey,
            string model,
            string prompt,
            byte[] imageBytes,
            string imageMimeType,
            string resolution,
            int durationSeconds,
            string aspectRatio,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("No Gemini API key is configured.");
            if (imageBytes == null || imageBytes.Length == 0)
                throw new InvalidOperationException("The source image is empty.");

            string requestJson = BuildRequestJson(
                model, prompt, imageBytes, imageMimeType,
                resolution, durationSeconds, aspectRatio);

            using var request = new HttpRequestMessage(HttpMethod.Post, InteractionsUrl)
            {
                Content = new StringContent(requestJson, Encoding.UTF8, "application/json")
            };
            // Header rather than query string so the key stays out of logs.
            request.Headers.Add("x-goog-api-key", apiKey);

            using HttpResponseMessage response = await Http.SendAsync(request, ct);
            string body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(ExtractErrorMessage(body, response));

            return ExtractVideoBytes(body);
        }

        private static string BuildRequestJson(
            string model,
            string prompt,
            byte[] imageBytes,
            string imageMimeType,
            string resolution,
            int durationSeconds,
            string aspectRatio)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("model", model);

                // input is an ordered list of typed parts: the reference image
                // first, then the text prompt that describes the motion.
                w.WriteStartArray("input");

                w.WriteStartObject();
                w.WriteString("type", "image");
                w.WriteString("data", Convert.ToBase64String(imageBytes));
                w.WriteString("mime_type", imageMimeType);
                w.WriteEndObject();

                w.WriteStartObject();
                w.WriteString("type", "text");
                w.WriteString("text", prompt);
                w.WriteEndObject();

                w.WriteEndArray();

                w.WriteStartObject("response_format");
                w.WriteString("type", "video");
                w.WriteString("resolution", NormalizeResolution(resolution));
                w.WriteString("duration", $"{ClampDuration(durationSeconds)}s");
                w.WriteString("aspect_ratio", NormalizeAspectRatio(aspectRatio));
                // Ask for the bytes in the response rather than a stored URI, so
                // there is nothing to fetch afterwards and nothing left server-side.
                w.WriteString("delivery", "inline");
                w.WriteEndObject();

                w.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>
        /// The API spells 4K lowercase ("4k"); the settings file and older UI use
        /// "4K". Normalize rather than reject, and fall back to the API default.
        /// </summary>
        private static string NormalizeResolution(string resolution)
        {
            if (string.IsNullOrWhiteSpace(resolution))
                return "720p";

            string normalized = resolution.Trim().ToLowerInvariant();
            return SupportedResolutions.Contains(normalized) ? normalized : "720p";
        }

        private static string NormalizeAspectRatio(string aspectRatio)
        {
            if (string.IsNullOrWhiteSpace(aspectRatio))
                return "16:9";

            string normalized = aspectRatio.Trim();
            return SupportedAspectRatios.Contains(normalized) ? normalized : "16:9";
        }

        private static int ClampDuration(int seconds)
        {
            if (seconds < MinDurationSeconds) return MinDurationSeconds;
            if (seconds > MaxDurationSeconds) return MaxDurationSeconds;
            return seconds;
        }

        /// <summary>
        /// Pulls the MP4 out of the response. The payload sits in a step's
        /// content list as a base64 "video" part, alongside non-video steps such
        /// as the model's "thought" step — so scan rather than assume a position.
        /// </summary>
        private static byte[] ExtractVideoBytes(string body)
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("steps", out JsonElement steps)
                && steps.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement step in steps.EnumerateArray())
                {
                    if (!step.TryGetProperty("content", out JsonElement content)
                        || content.ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (JsonElement part in content.EnumerateArray())
                    {
                        if (!part.TryGetProperty("type", out JsonElement type)
                            || type.GetString() != "video")
                            continue;

                        if (part.TryGetProperty("data", out JsonElement data))
                        {
                            string base64 = data.GetString();
                            if (!string.IsNullOrEmpty(base64))
                                return Convert.FromBase64String(base64);
                        }
                    }
                }
            }

            // Completed without a video part: surface the status rather than a
            // null reference further up.
            string status = root.TryGetProperty("status", out JsonElement s)
                ? s.GetString()
                : "unknown";
            Debug.WriteLine($"Interactions response contained no video. Status: {status}");
            throw new InvalidOperationException(
                $"The model returned no video (status: {status}).");
        }

        /// <summary>
        /// The Interactions API reports problems as
        /// {"error":{"message":"...","code":"invalid_request"}}, and its messages
        /// are specific enough to show the user verbatim.
        /// </summary>
        private static string ExtractErrorMessage(string body, HttpResponseMessage response)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out JsonElement error)
                    && error.TryGetProperty("message", out JsonElement message))
                {
                    string text = message.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                        return text;
                }
            }
            catch (JsonException)
            {
                // Fall through to the generic message below.
            }

            return $"Video request failed: {(int)response.StatusCode} {response.ReasonPhrase}";
        }
    }
}
