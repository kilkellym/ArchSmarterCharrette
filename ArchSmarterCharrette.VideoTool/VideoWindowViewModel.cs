using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ArchSmarterCharrette.VideoTool.Data;

namespace ArchSmarterCharrette.VideoTool
{
    public class VideoWindowViewModel : INotifyPropertyChanged
    {
        private string _renderedImagePath;
        private readonly VideoSettingsManager _settingsManager;
        private CancellationTokenSource _cts;

        public VideoWindowViewModel(string renderedImagePath)
        {
            _renderedImagePath = renderedImagePath;
            _settingsManager = new VideoSettingsManager();

            // Load camera motion presets
            MotionPresets = new ObservableCollection<CameraMotionPreset>(
                CameraMotionPreset.GetDefaults());
            _selectedMotionPreset = MotionPresets.FirstOrDefault();

            // Load video model options
            VideoModels = new ObservableCollection<string>(
                _settingsManager.GetAvailableVideoModels());
            string savedModel = _settingsManager.GetVideoModel();
            _selectedVideoModel = VideoModels.Contains(savedModel)
                ? savedModel
                : VideoModels.FirstOrDefault();

            // Load resolution options (model-dependent)
            List<string> validResolutions = GetValidResolutions(_selectedVideoModel);
            Resolutions = new ObservableCollection<string>(validResolutions);
            string savedResolution = _settingsManager.GetVideoResolution();
            _selectedResolution = validResolutions.Contains(savedResolution)
                ? savedResolution
                : validResolutions.First();

            // Load duration options (model- and resolution-dependent)
            List<int> validDurations = GetValidDurations(_selectedVideoModel, _selectedResolution);
            Durations = new ObservableCollection<int>(validDurations);
            int savedDuration = _settingsManager.GetVideoDuration();
            _selectedDuration = validDurations.Contains(savedDuration)
                ? savedDuration
                : OmniVideoClient.DefaultDurationSeconds;

            // Start with empty video gallery (populated as videos are generated)
            VideoGalleryItems = new ObservableCollection<VideoGalleryItem>();

            // Load thumbnail if an image was provided (shortcut/CLI mode)
            if (!string.IsNullOrEmpty(_renderedImagePath) && System.IO.File.Exists(_renderedImagePath))
            {
                LoadThumbnail();
                _statusText = "Select a camera motion and click Generate.";
                _statusColor = Brushes.Gray;
                _canGenerate = true;
            }
            else
            {
                _renderedImagePath = "";
                _statusText = "Select a source image to get started.";
                _statusColor = Brushes.Gray;
                _canGenerate = false;
            }

            // Swap the seeded dropdown for the live list in the background, so
            // the window opens immediately and the models shown are ones the key
            // can actually use. Fire-and-forget: a failure leaves the saved list.
            _ = RefreshVideoModelsAsync();
        }

        // -- Video gallery --

        public ObservableCollection<VideoGalleryItem> VideoGalleryItems { get; }

        public bool HasVideoGalleryItems => VideoGalleryItems.Count > 0;

        public void PlayVideo(VideoGalleryItem item)
        {
            item?.Play();
        }

        /// <summary>
        /// Deletes a video and its companion thumbnail from disk, and removes it from the gallery.
        /// </summary>
        public void DeleteVideoItem(VideoGalleryItem item)
        {
            if (item == null)
                return;

            try
            {
                if (System.IO.File.Exists(item.FilePath))
                    System.IO.File.Delete(item.FilePath);

                string thumbPath = VideoGalleryItem.GetThumbnailPath(item.FilePath);
                if (System.IO.File.Exists(thumbPath))
                    System.IO.File.Delete(thumbPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error deleting video: {ex.Message}");
            }

            VideoGalleryItems.Remove(item);
            OnPropertyChanged(nameof(HasVideoGalleryItems));
        }

        private bool _isGalleryOpen;
        public bool IsGalleryOpen
        {
            get => _isGalleryOpen;
            set { _isGalleryOpen = value; OnPropertyChanged(); }
        }

        public void ToggleGallery()
        {
            IsGalleryOpen = !IsGalleryOpen;
        }

        // -- Source image selection --

        public bool HasSourceImage =>
            !string.IsNullOrEmpty(_renderedImagePath) && System.IO.File.Exists(_renderedImagePath);

        private string _sourceImageLabel = "No image selected";
        public string SourceImageLabel
        {
            get => _sourceImageLabel;
            private set { _sourceImageLabel = value; OnPropertyChanged(); }
        }

        public void BrowseForImage()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select source image for video",
                Filter = "Image Files|*.png;*.jpg;*.jpeg;*.bmp|All Files|*.*"
            };

            if (dialog.ShowDialog() == true)
            {
                SetSourceImage(dialog.FileName);
            }
        }

        private void SetSourceImage(string filePath)
        {
            _renderedImagePath = filePath;
            LoadThumbnail();
            SourceImageLabel = Path.GetFileName(filePath);
            CanGenerate = !_isGenerating;
            StatusText = "Select a camera motion and click Generate.";
            StatusColor = Brushes.Gray;
            OnPropertyChanged(nameof(HasSourceImage));
            OnPropertyChanged(nameof(Thumbnail));
        }

        // -- Source image thumbnail --

        private BitmapImage _thumbnail;
        public BitmapImage Thumbnail => _thumbnail;

        private void LoadThumbnail()
        {
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(_renderedImagePath);
                bitmap.DecodePixelWidth = 360;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();
                _thumbnail = bitmap;
                SourceImageLabel = Path.GetFileName(_renderedImagePath);
            }
            catch
            {
                _thumbnail = null;
            }
        }

        // -- Camera motion preset --

        public ObservableCollection<CameraMotionPreset> MotionPresets { get; }

        private CameraMotionPreset _selectedMotionPreset;
        public CameraMotionPreset SelectedMotionPreset
        {
            get => _selectedMotionPreset;
            set { _selectedMotionPreset = value; OnPropertyChanged(); }
        }

        // -- Custom motion text --

        private string _customMotionText = "";
        public string CustomMotionText
        {
            get => _customMotionText;
            set { _customMotionText = value; OnPropertyChanged(); }
        }

        // -- Video model --

        public ObservableCollection<string> VideoModels { get; }

        private string _selectedVideoModel;
        public string SelectedVideoModel
        {
            get => _selectedVideoModel;
            set
            {
                _selectedVideoModel = value;
                OnPropertyChanged();
                _settingsManager.SetVideoModel(value);
                RefreshResolutionsForModel();
                RefreshDurationsForModel();
            }
        }

        /// <summary>
        /// Replaces the model dropdown with the video models the API key can
        /// actually reach, queried from ListModels at startup.
        ///
        /// The dropdown is seeded synchronously from Charrette.json so the window
        /// opens without waiting on the network; this then swaps in the live list.
        /// Google retires model IDs on its own schedule, so a hardcoded ID can go
        /// stale and fail at generation time with a 404 that names the model.
        ///
        /// Failures are non-fatal: the configured list stays in place, and the
        /// status line says the list could not be refreshed.
        /// </summary>
        private async Task RefreshVideoModelsAsync(CancellationToken ct = default)
        {
            string apiKey = _settingsManager.GetGeminiApiKey();
            if (string.IsNullOrWhiteSpace(apiKey))
                return;

            List<string> liveModels;
            try
            {
                liveModels = await VideoModelCatalog.FetchVideoModelsAsync(apiKey, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (liveModels == null || liveModels.Count == 0)
            {
                // Either the lookup failed or the key has no video models at all.
                // Leave the configured list alone and say so, rather than handing
                // the user an empty dropdown.
                StatusText = "Could not refresh the model list from the API — "
                             + "showing saved models, which may be out of date.";
                StatusColor = new SolidColorBrush(Color.FromRgb(0xC0, 0x80, 0x00));
                return;
            }

            // ObservableCollection must be mutated on the UI thread.
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                string previous = _selectedVideoModel;

                VideoModels.Clear();
                foreach (string model in liveModels)
                    VideoModels.Add(model);

                // Keep the user's choice if it survived; otherwise take the newest.
                SelectedVideoModel = liveModels.Contains(previous)
                    ? previous
                    : liveModels[0];
            });

            // Cache for the next launch so the offline fallback stays current.
            _settingsManager.SetAvailableVideoModels(liveModels);
        }

        // -- Resolution --

        public ObservableCollection<string> Resolutions { get; }

        private string _selectedResolution;
        public string SelectedResolution
        {
            get => _selectedResolution;
            set
            {
                _selectedResolution = value;
                OnPropertyChanged();
                _settingsManager.SetVideoResolution(value);
                RefreshDurationsForModel();
            }
        }

        // -- Duration --

        public ObservableCollection<int> Durations { get; }

        private int _selectedDuration;
        public int SelectedDuration
        {
            get => _selectedDuration;
            set
            {
                _selectedDuration = value;
                OnPropertyChanged();
                _settingsManager.SetVideoDuration(value);
            }
        }

        /// <summary>
        /// Returns the valid resolutions for a given model.
        ///
        /// Gemini Omni accepts 360p, 720p, 1080p and 4k for video output —
        /// confirmed against the Interactions API, which rejects anything else
        /// with an explicit list of supported values.
        /// </summary>
        private static List<string> GetValidResolutions(string modelName)
        {
            return new List<string>(OmniVideoClient.SupportedResolutions);
        }

        private void RefreshResolutionsForModel()
        {
            List<string> validResolutions = GetValidResolutions(_selectedVideoModel);
            string previousSelection = _selectedResolution;

            Resolutions.Clear();
            foreach (string r in validResolutions)
                Resolutions.Add(r);

            // Keep previous selection if still valid, otherwise pick the first (720p)
            if (validResolutions.Contains(previousSelection))
                SelectedResolution = previousSelection;
            else
                SelectedResolution = validResolutions.First();
        }

        /// <summary>
        /// Returns the valid duration values, in seconds.
        ///
        /// Gemini Omni takes any whole second from 3 to 15 — unlike Veo, which
        /// only accepted a few discrete lengths and pinned 1080p/4K to 8s. Both
        /// bounds are enforced by the API, which rejects anything outside them.
        /// </summary>
        private static List<int> GetValidDurations(string modelName, string resolution)
        {
            var durations = new List<int>();
            for (int seconds = OmniVideoClient.MinDurationSeconds;
                 seconds <= OmniVideoClient.MaxDurationSeconds;
                 seconds++)
            {
                durations.Add(seconds);
            }
            return durations;
        }

        private void RefreshDurationsForModel()
        {
            List<int> validDurations = GetValidDurations(_selectedVideoModel, _selectedResolution);
            int previousSelection = _selectedDuration;

            Durations.Clear();
            foreach (int d in validDurations)
                Durations.Add(d);

            // Keep previous selection if still valid, otherwise fall back to the
            // standard length rather than the longest (and costliest) option.
            if (validDurations.Contains(previousSelection))
                SelectedDuration = previousSelection;
            else
                SelectedDuration = OmniVideoClient.DefaultDurationSeconds;
        }

        // -- Version --

        /// <summary>
        /// Shown next to the window title, e.g. "v1.1". Read from the assembly
        /// version so it can't drift from the build.
        /// </summary>
        public string VersionText { get; } = FormatVersion(typeof(VideoWindowViewModel).Assembly.GetName().Version);

        private static string FormatVersion(Version version)
        {
            if (version == null)
                return "";
            return version.Build > 0
                ? $"v{version.Major}.{version.Minor}.{version.Build}"
                : $"v{version.Major}.{version.Minor}";
        }

        // -- Generation state --

        private bool _isGenerating;
        public bool IsGenerating
        {
            get => _isGenerating;
            set { _isGenerating = value; OnPropertyChanged(); }
        }

        private bool _canGenerate;
        public bool CanGenerate
        {
            get => _canGenerate;
            set { _canGenerate = value; OnPropertyChanged(); }
        }

        private string _statusText;
        public string StatusText
        {
            get => _statusText;
            set { _statusText = value; OnPropertyChanged(); }
        }

        private Brush _statusColor;
        public Brush StatusColor
        {
            get => _statusColor;
            set { _statusColor = value; OnPropertyChanged(); }
        }

        // -- Generate video (async, runs inline) --

        public async Task GenerateVideoAsync()
        {
            string apiKey = _settingsManager.GetGeminiApiKey();
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                StatusText = "API key is not set. Add your Google API key to Charrette.json in\n" +
                             VideoSettingsManager.GetSettingsFilePath();
                StatusColor = Brushes.Red;
                return;
            }

            if (!System.IO.File.Exists(_renderedImagePath))
            {
                StatusText = "Source image not found on disk.";
                StatusColor = Brushes.Red;
                return;
            }

            _cts = new CancellationTokenSource();
            IsGenerating = true;
            CanGenerate = false;

            try
            {
                await RunVideoGenerationAsync(apiKey, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                StatusText = "Cancelled.";
                StatusColor = Brushes.Gray;
            }
            catch (Exception ex)
            {
                StatusText = $"Error: {ex.Message}";
                StatusColor = Brushes.Red;
                Debug.WriteLine($"Video generation error: {ex}");
            }
            finally
            {
                IsGenerating = false;
                CanGenerate = HasSourceImage;
            }
        }

        public void CancelGeneration()
        {
            _cts?.Cancel();
        }

        private async Task RunVideoGenerationAsync(string apiKey, CancellationToken ct)
        {
            // Read image bytes
            StatusText = "Reading source image...";
            StatusColor = new SolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA0));

            byte[] imageBytes = await System.IO.File.ReadAllBytesAsync(_renderedImagePath, ct);

            // Determine MIME type
            string ext = Path.GetExtension(_renderedImagePath).ToLowerInvariant();
            string mimeType = ext switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".bmp" => "image/bmp",
                _ => "image/png"
            };

            // Build the prompt
            string prompt = BuildVideoPrompt();
            Debug.WriteLine($"Video prompt: {prompt}");

            // Show the prompt briefly so user can verify settings are applied
            StatusText = $"Prompt: {prompt.Substring(0, Math.Min(prompt.Length, 120))}...";
            StatusColor = new SolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA0));
            await Task.Delay(1500, ct);

            // Submit to the Interactions API.
            //
            // Unlike the old Veo path there is nothing to poll: the call blocks
            // until the clip is finished and hands back the MP4 bytes inline.
            // Elapsed time is reported from a local timer so the window does not
            // look frozen while that one request is in flight.
            StatusText = "Submitting video request...";

            var stopwatch = Stopwatch.StartNew();
            using var ticker = new System.Threading.Timer(
                _ => StatusText = $"Generating video... ({stopwatch.Elapsed.TotalSeconds:F0}s elapsed)",
                null,
                TimeSpan.FromSeconds(2),
                TimeSpan.FromSeconds(2));

            byte[] videoBytes;
            try
            {
                videoBytes = await OmniVideoClient.GenerateAsync(
                    apiKey: apiKey,
                    model: SelectedVideoModel,
                    prompt: prompt,
                    imageBytes: imageBytes,
                    imageMimeType: mimeType,
                    resolution: SelectedResolution,
                    durationSeconds: SelectedDuration,
                    aspectRatio: "16:9",
                    ct: ct);
            }
            finally
            {
                ticker.Change(Timeout.Infinite, Timeout.Infinite);
                stopwatch.Stop();
            }

            // Write the video out
            StatusText = "Saving video...";

            string outputFolder = _settingsManager.GetVideoOutputFolder();
            if (!Directory.Exists(outputFolder))
                Directory.CreateDirectory(outputFolder);

            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string outputPath = Path.Combine(outputFolder, $"ArchSmarterCharrette_Video_{timestamp}.mp4");

            await System.IO.File.WriteAllBytesAsync(outputPath, videoBytes, ct);

            // Save a thumbnail of the source image alongside the video
            VideoGalleryItem.SaveThumbnail(outputPath, _renderedImagePath);

            // Add the new video to the gallery sidebar
            var newItem = new VideoGalleryItem(outputPath);
            VideoGalleryItems.Insert(0, newItem);
            OnPropertyChanged(nameof(HasVideoGalleryItems));

            StatusText = $"Video saved to:\n{outputPath}";
            StatusColor = new SolidColorBrush(Color.FromRgb(0x6E, 0xC9, 0x6E));

            // Open in default viewer
            Process.Start(new ProcessStartInfo(outputPath) { UseShellExecute = true });
        }

        private string BuildVideoPrompt()
        {
            string motionPhrase = _selectedMotionPreset?.PromptText ?? "";
            string custom = _customMotionText?.Trim() ?? "";

            var sb = new System.Text.StringBuilder();
            sb.Append("Animate this architectural image into a video.");

            if (!string.IsNullOrEmpty(motionPhrase))
                sb.Append($" Camera: {motionPhrase}");

            if (!string.IsNullOrEmpty(custom))
                sb.Append($" {custom}");

            if (string.IsNullOrEmpty(motionPhrase) && string.IsNullOrEmpty(custom))
                return "Animate this architectural rendering with gentle ambient motion.";

            return sb.ToString();
        }

        // -- INotifyPropertyChanged --

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
