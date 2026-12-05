using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;

namespace ArchSmarterCharrette.VideoTool.Data
{
    /// <summary>
    /// Discovers the video-capable models the caller's API key can actually reach,
    /// by calling the Gemini ModelService.ListModels endpoint
    /// (GET https://generativelanguage.googleapis.com/v1beta/models).
    ///
    /// This replaces relying solely on the hardcoded AvailableVideoModels list in
    /// Charrette.json. Google retires model IDs on its own schedule — the Veo 3.1
    /// preview IDs were shut down on the Gemini API on 2026-10-22 — and a stale
    /// hardcoded ID surfaces as a confusing 404:
    ///
    ///     "models/veo-3.1-generate-preview is not found for API version v1beta,
    ///      or is not supported for predictLongRunning."
    ///
    /// Listing at runtime means the dropdown shows what the key can use today.
    /// The config list is kept as an offline fallback, and is refreshed from the
    /// last successful lookup so it stays current between runs.
    /// </summary>
    public static class VideoModelCatalog
    {
        private const string ListModelsUrl =
            "https://generativelanguage.googleapis.com/v1beta/models?pageSize=1000";

        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        /// <summary>
        /// Queries ListModels and returns the IDs of models that can generate video,
        /// newest first. Returns an empty list if the call fails or the key has no
        /// video models — callers should fall back to their configured list and
        /// surface the difference rather than treating empty as fatal.
        /// </summary>
        /// <remarks>
        /// Model IDs come back fully qualified ("models/veo-3.1-generate-001");
        /// the trailing segment is what the generation APIs expect, so we strip
        /// the prefix.
        /// </remarks>
        public static async Task<List<string>> FetchVideoModelsAsync(
            string apiKey,
            CancellationToken ct = default)
        {
            var results = new List<string>();

            if (string.IsNullOrWhiteSpace(apiKey))
                return results;

            try
            {
                // The key goes in a header rather than the query string so it does
                // not end up in logs or proxy history.
                using var request = new HttpRequestMessage(HttpMethod.Get, ListModelsUrl);
                request.Headers.Add("x-goog-api-key", apiKey);

                using HttpResponseMessage response = await Http.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                {
                    Debug.WriteLine($"ListModels failed: {(int)response.StatusCode} {response.ReasonPhrase}");
                    return results;
                }

                string json = await response.Content.ReadAsStringAsync(ct);
                using JsonDocument doc = JsonDocument.Parse(json);

                if (!doc.RootElement.TryGetProperty("models", out JsonElement models))
                    return results;

                foreach (JsonElement model in models.EnumerateArray())
                {
                    string name = model.TryGetProperty("name", out JsonElement n)
                        ? n.GetString()
                        : null;
                    if (string.IsNullOrEmpty(name))
                        continue;

                    string id = name.StartsWith("models/")
                        ? name.Substring("models/".Length)
                        : name;

                    var methods = new List<string>();
                    if (model.TryGetProperty("supportedGenerationMethods", out JsonElement ms))
                    {
                        foreach (JsonElement m in ms.EnumerateArray())
                            methods.Add(m.GetString() ?? "");
                    }

                    if (IsVideoModel(id, methods))
                        results.Add(id);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ListModels error: {ex.Message}");
                return new List<string>();
            }

            results.Sort(CompareModelIds);
            return results;
        }

        /// <summary>
        /// Decides whether a listed model can generate video from a still image.
        ///
        /// ListModels has no "produces video" flag, so this matches on the two
        /// shapes Google actually ships:
        ///   - Veo models, which advertise the long-running predict method;
        ///   - Gemini Omni models, which generate video through the Interactions
        ///     API but only advertise generateContent, so they must be matched
        ///     by name.
        ///
        /// Deliberately excluded: genie-* (real-time interactive world models, not
        /// image-to-video) and lyria-* (music).
        /// </summary>
        private static bool IsVideoModel(string id, List<string> supportedMethods)
        {
            if (supportedMethods.Contains("predictLongRunning"))
                return true;

            if (id.StartsWith("veo-", StringComparison.OrdinalIgnoreCase))
                return true;

            if (id.StartsWith("gemini-omni", StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        /// <summary>
        /// Orders models newest-first so the dropdown defaults to the current
        /// generation: Veo ahead of Omni, then by descending version number.
        /// </summary>
        private static int CompareModelIds(string a, string b)
        {
            int familyA = a.StartsWith("veo-", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
            int familyB = b.StartsWith("veo-", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
            if (familyA != familyB)
                return familyA.CompareTo(familyB);

            double versionA = ExtractVersion(a);
            double versionB = ExtractVersion(b);
            if (versionA != versionB)
                return versionB.CompareTo(versionA);

            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Pulls the first "major.minor" number out of a model ID
        /// ("veo-3.1-generate-001" -> 3.1). Returns 0 when there is none.
        /// </summary>
        private static double ExtractVersion(string id)
        {
            var match = System.Text.RegularExpressions.Regex.Match(id, @"(\d+)(?:\.(\d+))?");
            if (!match.Success)
                return 0;

            double major = double.Parse(match.Groups[1].Value);
            double minor = match.Groups[2].Success
                ? double.Parse(match.Groups[2].Value) / 10.0
                : 0;
            return major + minor;
        }
    }
}
