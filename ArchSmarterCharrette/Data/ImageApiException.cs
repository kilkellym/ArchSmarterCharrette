namespace ArchSmarterCharrette.Data
{
    /// <summary>
    /// An error from an image provider's API or from parsing its response.
    /// Carries the raw response body for diagnostic display.
    /// </summary>
    public class ImageApiException : Exception
    {
        public string ResponseJson { get; }

        public ImageApiException(string message, string responseJson)
            : base(message)
        {
            ResponseJson = responseJson;
        }
    }
}
