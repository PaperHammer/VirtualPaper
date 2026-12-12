using System;
using System.Collections.Generic;
using System.Linq;
using VirtualPaper.Common.Utils.Files;
using VirtualPaper.Models.Cores.Interfaces;
using VirtualPaper.Models.Mvvm;

namespace VirtualPaper.PlayerWeb.Core.ViewModels {
    public partial class GeneralInfoViewModel : ObservableObject {
        public const string PayloadKey = nameof(GeneralInfoViewModel);
        #region wallpaper data
        private string? _title;
        public string? Title {
            get => _title;
            private set {
                if (_title == value) return;
                _title = value;
                IsTitleVisible = !string.IsNullOrWhiteSpace(_title);
                OnPropertyChanged();
            }
        }

        private string? _desc;
        public string? Desc {
            get => _desc;
            private set {
                if (_desc == value) return;
                _desc = value;
                IsDescVisible = !string.IsNullOrWhiteSpace(_desc);
                OnPropertyChanged();
            }
        }

        private string? _authors;
        public string? Authors {
            get => _authors;
            private set {
                if (_authors == value) return;
                _authors = value;
                AuthorList = [.. (_authors ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
                IsAuthorListVisible = AuthorList.Count > 0;
                OnPropertyChanged();
            }
        }

        private string? _tags;
        public string? Tags {
            get => _tags;
            private set {
                if (_tags == value) return;
                _tags = value;
                TagList = [.. WallpaperTags.Normalize([_tags ?? ""])];
                IsTagListVisible = TagList.Count > 0;
                OnPropertyChanged();
            }
        }

        private string? _publishDate;
        public string? PublishDate {
            get => _publishDate;
            private set {
                if (_publishDate == value) return;
                _publishDate = value;
                if (!string.IsNullOrEmpty(_publishDate)) {
                    IsPublishDateVisible = true;
                    OnPropertyChanged();
                }
            }
        }

        private List<string> _authorList = [];
        public List<string> AuthorList {
            get => _authorList;
            private set { _authorList = value; OnPropertyChanged(); OnPropertyChanged(nameof(AuthorDisplayText)); }
        }

        public string AuthorDisplayText => string.Join("; ", AuthorList);

        private List<string> _tagList = [];
        public List<string> TagList {
            get => _tagList;
            private set { _tagList = value; OnPropertyChanged(); }
        }
        //public double Rating { get; set; } = -1;
        //public double RatingText { get; set; } = 0;

        private bool _isTitleVisible;
        public bool IsTitleVisible {
            get => _isTitleVisible;
            private set {
                if (_isTitleVisible != value) {
                    _isTitleVisible = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool _isDescVisible;
        public bool IsDescVisible {
            get => _isDescVisible;
            private set {
                if (_isDescVisible != value) {
                    _isDescVisible = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool _isAuthorListVisible;
        public bool IsAuthorListVisible {
            get => _isAuthorListVisible;
            private set {
                if (_isAuthorListVisible != value) {
                    _isAuthorListVisible = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool _isTagListVisible;
        public bool IsTagListVisible {
            get => _isTagListVisible;
            private set {
                if (_isTagListVisible != value) {
                    _isTagListVisible = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool _isPublishDateVisible;
        public bool IsPublishDateVisible {
            get => _isPublishDateVisible;
            private set {
                if (_isPublishDateVisible != value) {
                    _isPublishDateVisible = value;
                    OnPropertyChanged();
                }
            }
        }


        private string _resolution = string.Empty;
        public string Resolution {
            get => _resolution;
            private set {
                if (_resolution != value) {
                    _resolution = value;
                    OnPropertyChanged();
                }
            }
        }

        private string _aspectRatio = string.Empty;
        public string AspectRatio {
            get => _aspectRatio;
            private set {
                if (_aspectRatio != value) {
                    _aspectRatio = value;
                    OnPropertyChanged();
                }
            }
        }

        private string _fileExtension = string.Empty;
        public string FileExtension {
            get => _fileExtension;
            private set {
                if (_fileExtension != value) {
                    _fileExtension = value;
                    OnPropertyChanged();
                }
            }
        }

        private string _fileSize = string.Empty;
        public string FileSize {
            get => _fileSize;
            private set {
                if (_fileSize != value) {
                    _fileSize = value;
                    OnPropertyChanged();
                }
            }
        }

        private string _versionInfo = string.Empty;
        public string VersionInfo {
            get => _versionInfo;
            private set {
                if (_versionInfo != value) {
                    _versionInfo = value;
                    OnPropertyChanged();
                }
            }
        }

        #endregion

        public GeneralInfoViewModel(IWpBasicData? wpBasicData, IEnumerable<string>? personalTags = null) {
            UpdateData(wpBasicData, personalTags);
        }

        // 由库保存成功后更新同一个模型，已打开的预览和详情页直接收到属性通知
        public void UpdateData(IWpBasicData? wpBasicData, IEnumerable<string>? personalTags = null) {
            if (wpBasicData == null) return;

            Title = wpBasicData.Title;
            Desc = wpBasicData.Desc;
            Authors = wpBasicData.Authors;
            Tags = string.Join(';', WallpaperTags.Normalize(new[] { wpBasicData.Tags }.Concat(personalTags ?? [])));
            //Rating = wpBasicData.Rating;

            Resolution = wpBasicData.Resolution;
            AspectRatio = AspectRatioUtil.Format(wpBasicData.AspectRatio, wpBasicData.Resolution);
            FileExtension = wpBasicData.FileExtension;
            FileSize = wpBasicData.FileSize;
            VersionInfo = $"App {wpBasicData.AppInfo.AppVersion} - Feature {wpBasicData.AppInfo.FileVersion}";
        }
    }
}
