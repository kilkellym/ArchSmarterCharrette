using System.Threading.Tasks;

namespace ArchSmarterCharrette.Data
{
    /// <summary>
    /// A provider that turns an exported view plus a text prompt into a rendered image.
    /// Implemented by <see cref="GeminiClient"/> and <see cref="OpenAiImageClient"/>.
    /// </summary>
    public interface IImageClient
    {
        /// <summary>
        /// Sends the source image and prompt to the provider and returns the rendered image bytes (PNG).
        /// </summary>
        /// <param name="imageBytes">The source image (PNG or JPEG).</param>
        /// <param name="mimeType">MIME type of the image, e.g. "image/png".</param>
        /// <param name="prompt">The assembled text prompt.</param>
        /// <param name="imageSize">Size tier ("512", "1K", "2K", "4K"). Empty string uses the provider default.</param>
        /// <param name="aspectRatio">Aspect ratio (e.g. "16:9"). Empty or "Default" follows the source image.</param>
        /// <param name="isEdit">True for a touch-up of an existing render rather than a fresh render.</param>
        Task<byte[]> RenderAsync(byte[] imageBytes, string mimeType, string prompt,
            string imageSize = "", string aspectRatio = "", bool isEdit = false);
    }
}
