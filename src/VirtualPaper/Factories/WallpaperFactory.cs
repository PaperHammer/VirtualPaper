using VirtualPaper.Common;
using VirtualPaper.Common.Runtime.Audio;
using VirtualPaper.Cores;
using VirtualPaper.Cores.Players.Web;
using VirtualPaper.Factories.Interfaces;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Services.Interfaces;

namespace VirtualPaper.Factories {
    public class WallpaperFactory : IWallpaperFactory {
        private readonly IUserSettingsService? _userSettings;
        private readonly ISystemAudioSource? _systemAudio;

        public WallpaperFactory(IUserSettingsService? userSettings = null, ISystemAudioSource? systemAudio = null) {
            _userSettings = userSettings;
            _systemAudio = systemAudio;
        }
        public IWpPlayer CreatePlayer(IWpPlayerData data, IMonitor? monitor, bool isPreview = false) {
            switch (data.RType) {
                case RuntimeType.RImage:
                case RuntimeType.RImage3D:
                case RuntimeType.RVideo:
                case RuntimeType.RWeb: {
                        return new WpPlayerWeb(data, monitor, isPreview, _systemAudio);
                    }

                    //case WallpaperType.web:
                    //case WallpaperType.webaudio:
                    //case WallpaperType.video:
                    //    switch (_userSetting.Settings.VideoPlayer)
                    //    {
                    //        case VirtualPaperMediaPlayer.wmf:
                    //            return new VideoWmfPlayer(_data.FilePath, _data,
                    //                _monitor, 0, _userSetting.Settings.WallpaperScaling);
                    //        case VirtualPaperMediaPlayer.mpv:
                    //            return new VideoMpvPlayer(_data.FilePath,
                    //                _data,
                    //                _monitor,
                    //                _wpCustomizeFolderFactory.CreateWpEffectFileUsing(_data, _monitor, _userSetting.Settings.WallpaperArrangement, _userSetting),
                    //                _userSetting.Settings.WallpaperScaling,
                    //                _userSetting.Settings.IsStartHwAccel,
                    //                isPreview);
                    //        case VirtualPaperMediaPlayer.vlc:
                    //            return new VideoVlcPlayer(_data.FilePath,
                    //                _data,
                    //                _monitor,
                    //                _userSetting.Settings.WallpaperScaling,
                    //                _userSetting.Settings.IsStartHwAccel);
                    //    }
                    //    break;
                    //case WallpaperType.gif:
                    //    switch (_userSetting.Settings.GifPlayer)
                    //    {
                    //        case VirtualPaperGifPlayer.mpv:
                    //            return new VideoMpvPlayer(_data.FilePath,
                    //                           _data,
                    //                           _monitor,
                    //                           _wpCustomizeFolderFactory.CreateWpEffectFileUsing(_data, _monitor, _userSetting.Settings.WallpaperArrangement, _userSetting),
                    //                           _userSetting.Settings.WallpaperScaling,
                    //                           _userSetting.Settings.IsStartHwAccel,
                    //                           isPreview);
                    //    }
                    //    break;
                    //case WallpaperType.picture:
                    //    switch (_userSetting.Settings.PicturePlayer)
                    //    {
                    //        case VirtualPaperPicturePlayer.winApi:
                    //            return new PictureWinApi(_data.FilePath, _data, _monitor, _userSetting.Settings.WallpaperArrangement, _userSetting.Settings.WallpaperScaling);
                    //        case VirtualPaperPicturePlayer.mpv:
                    //            return new VideoMpvPlayer(_data.FilePath,
                    //                              _data,
                    //                              _monitor,
                    //                              _wpCustomizeFolderFactory.CreateWpEffectFileUsing(_data, _monitor, _userSetting.Settings.WallpaperArrangement, _userSetting),
                    //                              _userSetting.Settings.WallpaperScaling,
                    //                              _userSetting.Settings.IsStartHwAccel,
                    //                              isPreview);
                    //        case VirtualPaperPicturePlayer.wmf:
                    //            return new VideoWmfPlayer(_data.FilePath, _data, _monitor, 0, _userSetting.Settings.WallpaperScaling);
                    //    }
                    //    break;
                    //case WallpaperType.app:
                    //case WallpaperType.bizhawk:
                    //case WallpaperType.unity:
                    //case WallpaperType.unityaudio:
                    //case WallpaperType.godot:
                    //    if (Constants.ApplicationType.IsMSIX)
                    //    {
                    //        throw new MsixNotAllowedException("Program wallpaper on MSIX package not allowed.");
                    //    }
                    //    else
                    //    {
                    //        return new ExtPrograms(_data.FilePath, _data, _monitor,
                    //          _userSetting.Settings.WallpaperWaitTime);
                    //    }
                    //case WallpaperType.videostream:
                    //    if (File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plugins", "mpv", "youtube-dl.exe")))
                    //    {
                    //        return new VideoMpvPlayer(_data.FilePath,
                    //            _data,
                    //            _monitor,
                    //            _wpCustomizeFolderFactory.CreateWpEffectFileUsing(_data, _monitor, _userSetting.Settings.WallpaperArrangement, _userSetting),
                    //            _userSetting.Settings.WallpaperScaling, _userSetting.Settings.IsStartHwAccel,
                    //            isPreview, _userSetting.Settings.StreamQuality);
                    //    }
                    //    else
                    //    {
                    //        return new WebCefSharpProcess(_data.FilePath,
                    //                _data,
                    //                _monitor,
                    //                _wpCustomizeFolderFactory.CreateWpEffectFileUsing(_data, _monitor, _userSetting.Settings.WallpaperArrangement, _userSetting),
                    //                _userSetting.Settings.WebDebugPort,
                    //                _userSetting.Settings.IsCefDiskCache,
                    //                _userSetting.Settings.AudioVolumeGlobal);
                    //    }
            }
            throw new PluginNotFoundException("Wallpaper player not found.");
        }

        public string? CreatePlayerStartArgs(
            IWpPlayerData data,
            bool isPreview,
            string? wpBasicDataFilePath = null) {
            return data.RType switch {
                RuntimeType.RImage or RuntimeType.RImage3D or RuntimeType.RVideo or RuntimeType.RWeb =>
                    new PlayerWebSrartArgs(data, isPreview, wpBasicDataFilePath, Settings: _userSettings?.Settings).ToJson(),
                _ => null
            };
        }

        #region exceptions
        public class MsixNotAllowedException : Exception {
            public MsixNotAllowedException() {
            }

            public MsixNotAllowedException(string message)
                : base(message) {
            }

            public MsixNotAllowedException(string message, Exception inner)
                : base(message, inner) {
            }
        }

        public class DepreciatedException : Exception {
            public DepreciatedException() {
            }

            public DepreciatedException(string message)
                : base(message) {
            }

            public DepreciatedException(string message, Exception inner)
                : base(message, inner) {
            }
        }

        public class PluginNotFoundException : Exception {
            public PluginNotFoundException() {
            }

            public PluginNotFoundException(string message)
                : base(message) {
            }

            public PluginNotFoundException(string message, Exception inner)
                : base(message, inner) {
            }
        }
        #endregion
    }
}
