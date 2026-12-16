namespace ArchSmarterCharrette.Data
{
    /// <summary>
    /// Works out which API a render model belongs to. The provider is inferred
    /// from the model ID so a single model dropdown can hold both Gemini and
    /// OpenAI models without a separate provider setting to keep in step.
    /// </summary>
    public static class ImageProviders
    {
        public const string Gemini = "Gemini";
        public const string OpenAi = "OpenAI";

        public static string ForModel(string modelName)
        {
            if (!string.IsNullOrEmpty(modelName) &&
                modelName.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase))
                return OpenAi;

            return Gemini;
        }

        public static bool IsOpenAi(string modelName) => ForModel(modelName) == OpenAi;
    }
}
