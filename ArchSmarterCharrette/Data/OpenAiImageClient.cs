using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace ArchSmarterCharrette.Data
{
    /// <summary>
    /// Renders an architectural image through OpenAI's Responses API
    /// (POST https://api.openai.com/v1/responses).
    ///
    /// GPT-6.3 Astra outputs text only and does not serve the Images endpoints
    /// (v1/images/generations, v1/images/edits). It renders by calling the
    /// hosted image_generation tool, which runs a GPT Image model. So the request
    /// sends the exported view and prompt to the mainline model, forces the
    /// image_generation tool, and reads the base64 PNG from the
    /// image_generation_call item in the response output.
    /// </summary>
    public class OpenAiImageClient : IImageClient
    {
        private const string ResponsesUrl = "https://api.openai.com/v1/responses";

        // Custom WIDTHxHEIGHT sizes must be multiples of 16 and fall inside this
        // pixel-count range.
        private const int SizeStep = 16;
        private const long MinPixels = 655_360;
        private const long MaxPixels = 8_294_400;

        /// <summary>
        /// The call is synchronous and a high-quality render can take a while,
        /// so allow well beyond HttpClient's 100-second default.
        /// </summary>
        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };

        private readonly string _apiKey;
        private readonly string _modelName;
        private readonly string _imageModel;
        private readonly string _quality;

        /// <param name="apiKey">OpenAI API key.</param>
        /// <param name="modelName">Mainline model that calls the tool, e.g. "gpt-6.3-astra".</param>
        /// <param name="imageModel">GPT Image model the tool runs. Empty lets OpenAI choose.</param>
        /// <param name="quality">low, medium, high, xhigh, max or auto. Empty omits it.</param>
        public OpenAiImageClient(string apiKey, string modelName, string imageModel, string quality)
        {
            _apiKey = apiKey;
            _modelName = modelName;
            _imageModel = imageModel;
            _quality = quality;
        }

        public async Task<byte[]> RenderAsync(byte[] imageBytes, string mimeType, string prompt,
            string imageSize = "", string aspectRatio = "", bool isEdit = false)
        {
            string size = ResolveSize(imageBytes, imageSize, aspectRatio);
            string requestJson = BuildRequestJson(imageBytes, mimeType, prompt, size, isEdit);

            using var request = new HttpRequestMessage(HttpMethod.Post, ResponsesUrl)
            {
                Content = new StringContent(requestJson, Encoding.UTF8, "application/json")
            };
            request.Headers.Add("Authorization", $"Bearer {_apiKey}");

            using HttpResponseMessage response = await Http.SendAsync(request);
            string responseJson = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                throw new ImageApiException(
                    ExtractErrorMessage(responseJson, response), responseJson);
            }

            return ExtractImageFromResponse(responseJson);
        }

        private string BuildRequestJson(byte[] imageBytes, string mimeType, string prompt,
            string size, bool isEdit)
        {
            string dataUrl = $"data:{mimeType};base64,{Convert.ToBase64String(imageBytes)}";

            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("model", _modelName);

                // Nothing needs to persist server-side between renders.
                w.WriteBoolean("store", false);

                w.WriteStartArray("input");
                w.WriteStartObject();
                w.WriteString("role", "user");
                w.WriteStartArray("content");

                w.WriteStartObject();
                w.WriteString("type", "input_text");
                w.WriteString("text", prompt);
                w.WriteEndObject();

                w.WriteStartObject();
                w.WriteString("type", "input_image");
                w.WriteString("image_url", dataUrl);
                w.WriteEndObject();

                w.WriteEndArray();   // content
                w.WriteEndObject();  // message
                w.WriteEndArray();   // input

                w.WriteStartArray("tools");
                w.WriteStartObject();
                w.WriteString("type", "image_generation");
                if (!string.IsNullOrWhiteSpace(_imageModel))
                    w.WriteString("model", _imageModel);
                w.WriteString("size", size);
                if (!string.IsNullOrWhiteSpace(_quality))
                    w.WriteString("quality", _quality);
                w.WriteString("output_format", "png");
                // Both modes start from the supplied image. "edit" asks the tool
                // to preserve it; a render is a new image guided by the view.
                w.WriteString("action", isEdit ? "edit" : "auto");
                w.WriteEndObject();
                w.WriteEndArray();

                // Make the model call the tool rather than answer in text.
                w.WriteStartObject("tool_choice");
                w.WriteString("type", "image_generation");
                w.WriteEndObject();

                w.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>
        /// Turns the Gemini-style size tier and aspect ratio from the render UI
        /// into an OpenAI WIDTHxHEIGHT. The tier sets the pixel count (1K is about
        /// 1024x1024 worth of pixels), the ratio sets the shape. "Default" or empty
        /// follows the source image's own proportions, which is what Gemini does.
        /// </summary>
        internal static string ResolveSize(byte[] imageBytes, string imageSize, string aspectRatio)
        {
            double ratio;
            if (!TryParseRatio(aspectRatio, out ratio) &&
                !TryGetPngRatio(imageBytes, out ratio))
            {
                return "auto";
            }

            long targetPixels = (imageSize ?? "").Trim().ToUpperInvariant() switch
            {
                "512" => 512L * 512,
                "2K" => 2048L * 2048,
                "4K" => 4096L * 4096,
                _ => 1024L * 1024
            };
            targetPixels = Math.Max(MinPixels, Math.Min(MaxPixels, targetPixels));

            double height = Math.Sqrt(targetPixels / ratio);
            double width = height * ratio;

            int w = RoundToStep(width);
            int h = RoundToStep(height);

            // Rounding can push the total just outside the allowed range.
            while ((long)w * h > MaxPixels)
            {
                if (w >= h) w -= SizeStep; else h -= SizeStep;
            }
            while ((long)w * h < MinPixels)
            {
                if (w <= h) w += SizeStep; else h += SizeStep;
            }

            return $"{w}x{h}";
        }

        private static int RoundToStep(double value)
        {
            int rounded = (int)Math.Round(value / SizeStep) * SizeStep;
            return Math.Max(SizeStep, rounded);
        }

        private static bool TryParseRatio(string aspectRatio, out double ratio)
        {
            ratio = 0;
            if (string.IsNullOrWhiteSpace(aspectRatio) ||
                string.Equals(aspectRatio, "Default", StringComparison.OrdinalIgnoreCase))
                return false;

            string[] parts = aspectRatio.Split(':');
            if (parts.Length != 2 ||
                !double.TryParse(parts[0], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double a) ||
                !double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double b) ||
                a <= 0 || b <= 0)
                return false;

            ratio = a / b;
            return true;
        }

        /// <summary>
        /// Reads width and height from a PNG's IHDR chunk (bytes 16-23, big-endian).
        /// </summary>
        private static bool TryGetPngRatio(byte[] bytes, out double ratio)
        {
            ratio = 0;
            if (bytes == null || bytes.Length < 24 ||
                bytes[0] != 0x89 || bytes[1] != 0x50 || bytes[2] != 0x4E || bytes[3] != 0x47)
                return false;

            int width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            int height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            if (width <= 0 || height <= 0)
                return false;

            ratio = (double)width / height;
            return true;
        }

        /// <summary>
        /// Finds the image_generation_call item in output[] and decodes its
        /// base64 result. If there is none, surfaces any text the model returned
        /// instead (usually a refusal or a question) so the user sees why.
        /// </summary>
        private static byte[] ExtractImageFromResponse(string responseJson)
        {
            using JsonDocument doc = JsonDocument.Parse(responseJson);
            JsonElement root = doc.RootElement;

            string modelText = null;

            if (root.TryGetProperty("output", out JsonElement output) &&
                output.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in output.EnumerateArray())
                {
                    string type = item.TryGetProperty("type", out JsonElement t) ? t.GetString() : null;

                    if (type == "image_generation_call" &&
                        item.TryGetProperty("result", out JsonElement result) &&
                        result.ValueKind == JsonValueKind.String)
                    {
                        string base64 = result.GetString();
                        if (!string.IsNullOrEmpty(base64))
                            return Convert.FromBase64String(base64);
                    }

                    if (type == "message" && modelText == null)
                        modelText = ExtractMessageText(item);
                }
            }

            string status = root.TryGetProperty("status", out JsonElement s) ? s.GetString() : "unknown";
            string message = string.IsNullOrWhiteSpace(modelText)
                ? $"OpenAI response did not contain an image (status: {status})."
                : $"OpenAI returned no image. The model said: {modelText}";

            throw new ImageApiException(message, responseJson);
        }

        private static string ExtractMessageText(JsonElement messageItem)
        {
            if (!messageItem.TryGetProperty("content", out JsonElement content) ||
                content.ValueKind != JsonValueKind.Array)
                return null;

            var sb = new StringBuilder();
            foreach (JsonElement part in content.EnumerateArray())
            {
                if (part.TryGetProperty("text", out JsonElement text) &&
                    text.ValueKind == JsonValueKind.String)
                    sb.Append(text.GetString());
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }

        /// <summary>
        /// OpenAI reports errors as {"error":{"message":"...","type":"...","code":"..."}}.
        /// </summary>
        private static string ExtractErrorMessage(string body, HttpResponseMessage response)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out JsonElement error) &&
                    error.ValueKind == JsonValueKind.Object &&
                    error.TryGetProperty("message", out JsonElement message))
                {
                    string text = message.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                        return text;
                }
            }
            catch (JsonException)
            {
                // Fall through to the generic message.
            }

            return $"OpenAI API returned {(int)response.StatusCode}: {response.ReasonPhrase}";
        }
    }
}
