using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using gamevault.Helper.Platform;
using gamevault.Models;
using gamevault.ViewModels;
using GameVault.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using YoutubeExplode;
using YoutubeExplode.Videos.Streams;

namespace gamevault.UserControls
{
    /// <summary>
    /// The trailers and gameplay videos of a game, played in a window over the page. Keeping the web player out of
    /// the game page lets the page scroll smoothly and no video starts by itself.
    /// </summary>
    public partial class TrailerPopup : UserControl
    {
        private readonly List<string> videos;
        private static YoutubeClient? youtube;

        public static void Open(GameMetadata metadata, string title) =>
            Open((metadata.Trailers ?? Array.Empty<string>()).Concat(metadata.Gameplays ?? Array.Empty<string>()).ToList(), title);

        /// <summary>Over the page; in the browser where no web page can be shown in the client (the first video).</summary>
        public static void Open(IReadOnlyList<string> videos, string title)
        {
            if (PlatformInfo.HasWebView)
                MainWindowViewModel.Instance.OpenPopup(new TrailerPopup(videos, title));
            else if (videos.Count > 0)
                PlatformInfo.OpenUrl(videos[0]);
        }

        /// <summary>A retro game's trailer (RomM knows one YouTube video), or any videos' links.</summary>
        public TrailerPopup(IEnumerable<string> videos, string title)
        {
            InitializeComponent();
            this.videos = videos.ToList();
            uiTitle.Text = title;
            Loaded += async (_, _) =>
            {
                Focus();
                await Load();
            };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Close();
                }
            };
        }

        /// <summary>A game page shows the button only when there is something to play.</summary>
        public static bool HasVideos(GameMetadata? metadata) => metadata?.Trailers?.Length > 0 || metadata?.Gameplays?.Length > 0;

        private async Task Load()
        {
            try
            {
                await uiPlayer.InitVideoPlayer();
                var urls = new List<Tuple<string, string>>();
                // The first one plays as soon as it is ready, the others are added after
                for (int i = 0; i < videos.Count; i++)
                {
                    var url = await PlayableUrl(videos[i]);
                    if (url == null)
                        continue;
                    urls.Add(url);
                    if (urls.Count == 1)
                    {
                        uiPlayer.SetMediaList(urls);
                        await uiPlayer.LoadFirstElement();
                        uiLoading.IsActive = false;
                        uiLoading.IsVisible = false;
                    }
                }
                uiPlayer.SetMediaList(urls);
                if (urls.Count == 0)
                    MainWindowViewModel.Instance.AppBarText = gamevault.Localization.Loc.T("The videos of this game could not be loaded");
            }
            catch (Exception ex) { Log.Ignored(ex); }
            uiLoading.IsActive = false;
            uiLoading.IsVisible = false;
        }

        /// <summary>YouTube links become the addresses of their video and audio streams; other links stay as they are.</summary>
        /// <param name="maxHeight">The tallest video taken (a small player does not need 4K); none: the best one.</param>
        internal static async Task<Tuple<string, string>?> PlayableUrl(string input, int? maxHeight = null)
        {
            try
            {
                if (!input.Contains("youtu", StringComparison.OrdinalIgnoreCase))
                    return new Tuple<string, string>(input, "");
                youtube ??= new YoutubeClient();
                var manifest = await youtube.Videos.Streams.GetManifestAsync(input);
                var streams = manifest.GetVideoStreams().ToList();
                var small = streams.Where(v => v.VideoQuality.MaxHeight <= (maxHeight ?? int.MaxValue)).ToList();
                // None small enough: the smallest there is
                var video = small.Count > 0 ? small.GetWithHighestVideoQuality() : streams.OrderBy(v => v.VideoQuality.MaxHeight).First();
                var audio = manifest.GetAudioStreams().GetWithHighestBitrate();
                return new Tuple<string, string>(video.Url, audio.Url);
            }
            catch (Exception ex)
            {
                Log.Ignored(ex);
                return null;
            }
        }

        private void Close_Click(object? sender, RoutedEventArgs e) => Close();

        private void Close()
        {
            try { uiPlayer.UnloadMediaSlider(); }
            catch (Exception ex) { Log.Ignored(ex); }
            MainWindowViewModel.Instance.ClosePopup();
        }
    }
}
