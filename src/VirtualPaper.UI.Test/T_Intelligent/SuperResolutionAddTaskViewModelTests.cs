using Moq;
using VirtualPaper.ML.SuperResolution.Interfaces;
using VirtualPaper.IntelligentPanel.ViewModels;

namespace VirtualPaper.UI.Test.T_Intelligent {
    // ====================================================================
    //  SuperResolutionAddTaskViewModel
    //  — 模式互斥 / 倍率联动 / OutputResolutionText / IsNextEnable / Clean
    // ====================================================================
    [TestClass]
    public class SuperResolutionAddTaskViewModelTests {
        private SuperResolutionAddTaskViewModel _vm = null!;

        [TestInitialize]
        public void Setup() {
            _vm = new SuperResolutionAddTaskViewModel(Mock.Of<IMediaEnhancementService>());
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task VideoFastQuality_IsCapturedPerTaskAndResetForImagesAndClean(bool restore) {
            var completion = new VirtualPaper.Common.Utils.ResettableCompletionSource<VirtualPaper.IntelligentPanel.Models.IIntelliData?>();
            _vm.IntelligentCTS = completion;
            SetSourceFile("source.mp4", 320, 240);
            _vm.IsQualityRestoreMode = restore;
            Assert.AreEqual(0, _vm.SelectedQualityIndex);
            Assert.IsTrue(_vm.ShowVideoQualityOptions);
            _vm.SelectedQualityIndex = 1;
            await _vm.OnNextStepClickedAsync();
            var data = (VirtualPaper.IntelligentPanel.Models.SuperResolutionData)(await completion.Task.WaitAsync(TimeSpan.FromSeconds(3)))!;
            Assert.AreEqual(VirtualPaper.ML.SuperResolution.EnhancementQuality.Fast, data.Quality);
            _vm.SourceFilePath = "source.png";
            Assert.IsFalse(_vm.ShowVideoQualityOptions);
            Assert.AreEqual(0, _vm.SelectedQualityIndex);
            _vm.SelectedQualityIndex = 1;
            _vm.Clean();
            Assert.AreEqual(0, _vm.SelectedQualityIndex);
        }

        [TestMethod]
        public void VideoQuality_IsHiddenForInterpolationOnlyAndInvalidChoicesAreIgnored() {
            SetSourceFile("source.mp4", 320, 240);
            _vm.SelectedQualityIndex = 1;
            _vm.SelectedQualityIndex = -1; _vm.SelectedQualityIndex = 2;
            Assert.AreEqual(1, _vm.SelectedQualityIndex);
            _vm.IsMag1x = true;
            Assert.IsFalse(_vm.ShowVideoQualityOptions);
            _vm.IsQualityRestoreMode = true;
            Assert.IsTrue(_vm.ShowVideoQualityOptions);
        }

        [TestMethod]
        [DataRow("source.png", 2, VirtualPaper.ML.SuperResolution.EnhancementQuality.Quality)]
        [DataRow("source.mp4", 1, VirtualPaper.ML.SuperResolution.EnhancementQuality.Quality)]
        [DataRow("source.mp4", 2, VirtualPaper.ML.SuperResolution.EnhancementQuality.Fast)]
        public void TaskQuality_IsNormalizedToTheActualProcessing(string path, int scale, VirtualPaper.ML.SuperResolution.EnhancementQuality expected) {
            var data = new VirtualPaper.IntelligentPanel.Models.SuperResolutionData(path, "1 KB", Path.GetExtension(path), 320, 240,
                VirtualPaper.IntelligentPanel.Models.EnhanceMode.SuperResolution, scale, (uint)(320 * scale), (uint)(240 * scale),
                quality: VirtualPaper.ML.SuperResolution.EnhancementQuality.Fast);
            Assert.AreEqual(expected, data.Quality);
            var item = new VirtualPaper.IntelligentPanel.Models.SuperResolutionTaskItem(data);
            Assert.AreEqual(path.EndsWith(".mp4") && scale != 1, item.ModeText.Contains(" · ", StringComparison.Ordinal));
        }

        [TestMethod]
        public async Task VideoPreflight_UsesTheInjectedServiceAndSelectedOutputSettings() {
            var completion = new VirtualPaper.Common.Utils.ResettableCompletionSource<VirtualPaper.IntelligentPanel.Models.IIntelliData?>();
            var service = new Mock<IMediaEnhancementService>(MockBehavior.Strict);
            service.Setup(s => s.CanEncodeVideoAsync(320, 240, 60, ".mp4", It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _vm = new SuperResolutionAddTaskViewModel(service.Object) { IntelligentCTS = completion };
            _vm.SetSourceSize(320, 240, 30);
            _vm.SourceFilePath = "source.mp4";
            _vm.IsQualityRestoreMode = true;
            _vm.SelectedFrameRateIndex = 3;

            await _vm.OnNextStepClickedAsync();

            var data = (VirtualPaper.IntelligentPanel.Models.SuperResolutionData)(await completion.Task.WaitAsync(TimeSpan.FromSeconds(3)))!;
            Assert.AreEqual(320u, data.TargetWidth); Assert.AreEqual(240u, data.TargetHeight);
            Assert.AreEqual(60, data.OutputFrameRate);
            service.Verify(s => s.CanEncodeVideoAsync(320, 240, 60, ".mp4", It.IsAny<CancellationToken>()), Times.Once);
            service.VerifyNoOtherCalls();
        }

        [TestMethod]
        [DataRow(".png", 0, 2560u, 1440u)]
        [DataRow(".mp4", 0, 2560u, 1440u)]
        [DataRow(".png", 1, 3840u, 2160u)]
        [DataRow(".mp4", 1, 3840u, 2160u)]
        [DataRow(".png", 2, 6144u, 3456u)]
        [DataRow(".mp4", 2, 6144u, 3456u)]
        [DataRow(".png", 3, 7680u, 4320u)]
        [DataRow(".mp4", 3, 7680u, 4320u)]
        public async Task ResolutionSelection_IsSharedByImagesAndVideos_AndCapturedInTheTask(string extension, int preset, uint width, uint height) {
            var completion = new VirtualPaper.Common.Utils.ResettableCompletionSource<VirtualPaper.IntelligentPanel.Models.IIntelliData?>();
            _vm.IntelligentCTS = completion;
            SetSourceFile("source" + extension, 640, 360);
            _vm.IsMag8x = true; // CPU 下原倍率不可选，不应影响独立的分辨率档位
            _vm.SelectedSizeModeIndex = 1;
            _vm.SelectedResolutionPreset = preset;
            Assert.IsTrue(_vm.IsNextEnable);
            await _vm.OnNextStepClickedAsync();
            var task = (VirtualPaper.IntelligentPanel.Models.SuperResolutionData)(await completion.Task.WaitAsync(TimeSpan.FromSeconds(3)))!;
            _vm.Clean();
            Assert.AreEqual(width, task.TargetWidth); Assert.AreEqual(height, task.TargetHeight);
            Assert.AreEqual(preset, task.ResolutionPreset);
            Assert.AreEqual(0, _vm.SelectedSizeModeIndex); Assert.AreEqual(0, _vm.SelectedResolutionPreset);
        }

        [TestMethod]
        [DataRow(0, false)]
        [DataRow(1, false)]
        [DataRow(2, false)]
        [DataRow(3, true)]
        public void Interpolation_IsAvailableOnlyForVideoWithAnIncreasedFrameRate(int choice, bool available) {
            _vm.SetSourceSize(320, 240, 30); _vm.SourceFilePath = "source.mp4";
            _vm.SelectedFrameRateIndex = choice;
            Assert.AreEqual(available, _vm.CanInterpolateFrameRate);
            _vm.SourceFilePath = "source.png";
            Assert.IsFalse(_vm.CanInterpolateFrameRate);
        }

        [TestMethod]
        [DataRow(0, null)]
        [DataRow(1, 24)]
        [DataRow(2, 30)]
        [DataRow(3, 60)]
        public async Task FrameRateChoice_IsCapturedPerTaskAndResets(int index, int? expected) {
            var completion = new VirtualPaper.Common.Utils.ResettableCompletionSource<VirtualPaper.IntelligentPanel.Models.IIntelliData?>();
            _vm.IntelligentCTS = completion;
            SetSourceFile("source.mp4", 320, 240);
            _vm.SelectedFrameRateIndex = index;
            await _vm.OnNextStepClickedAsync();
            var data = (VirtualPaper.IntelligentPanel.Models.SuperResolutionData)(await completion.Task.WaitAsync(TimeSpan.FromSeconds(3)))!;
            Assert.AreEqual(expected, data.OutputFrameRate);
            _vm.Clean();
            Assert.AreEqual(0, _vm.SelectedFrameRateIndex);
            Assert.IsNull(_vm.OutputFrameRate);
            Assert.IsNull(_vm.SourceFrameRateText);
        }

        [TestMethod]
        public void SourceVideo_MetadataContainsTheActualFrameRateAndCanSwitchBackToAnImage() {
            _vm.SetSourceSize(640, 360, 59.94);
            _vm.SourceFilePath = "source.mp4";
            Assert.IsTrue(_vm.IsVideoSource);
            Assert.IsNotNull(_vm.SourceFrameRateText);
            _vm.SetSourceSize(640, 360);
            _vm.SourceFilePath = "source.png";
            Assert.IsFalse(_vm.IsVideoSource);
            Assert.IsNull(_vm.SourceFrameRateText);
        }

        [TestMethod]
        public async Task ChangingFrameRate_ClearsFailedEncoderCheckWithoutCreatingATask() {
            var completion = new VirtualPaper.Common.Utils.ResettableCompletionSource<VirtualPaper.IntelligentPanel.Models.IIntelliData?>();
            _vm.IntelligentCTS = completion;
            _vm.SetSourceSize(320, 240, 0);
            _vm.SourceFilePath = "source.mp4";
            await _vm.OnNextStepClickedAsync();
            Assert.IsTrue(_vm.HasOutputSizeWarning);
            _vm.SelectedFrameRateIndex = 1;
            Assert.IsFalse(_vm.HasOutputSizeWarning);
            Assert.IsTrue(_vm.IsNextEnable);
            Assert.IsFalse(completion.Task.IsCompleted);
        }

        [TestMethod]
        public void SourcePickerGroups_ContainImagesVideosAndTheirUnionWithoutWebM() {
            var groups = SuperResolutionAddTaskViewModel.GetSourceFileTypeChoices().Values.ToArray();
            Assert.HasCount(3, groups);
            CollectionAssert.AreEquivalent(groups[1].Concat(groups[2]).ToArray(), groups[0]);
            Assert.Contains(".png", groups[1]); Assert.DoesNotContain(".mp4", groups[1]);
            Assert.Contains(".mp4", groups[2]); Assert.Contains(".mkv", groups[2]);
            Assert.DoesNotContain(".webm", groups[0]);
        }

        // 默认初始状态

        [TestMethod]
        [DataRow(".png", false)]
        [DataRow(".mp4", true)]
        public async Task OneTimes_KeepsSourceSizeAndAllowsInterpolationWithoutSuperResolution(string extension, bool video) {
            var completion = new VirtualPaper.Common.Utils.ResettableCompletionSource<VirtualPaper.IntelligentPanel.Models.IIntelliData?>();
            var service = new Mock<IMediaEnhancementService>(MockBehavior.Strict);
            service.Setup(s => s.CanEncodeVideoAsync(320, 240, 60, ".mp4", It.IsAny<CancellationToken>())).ReturnsAsync(true);
            _vm = new SuperResolutionAddTaskViewModel(service.Object) { IntelligentCTS = completion };
            _vm.SetSourceSize(320, 240, video ? 30 : null); _vm.SourceFilePath = "source" + extension;
            _vm.IsMag1x = true;
            _vm.SelectedFrameRateIndex = 3;
            Assert.IsTrue(_vm.IsNextEnable); Assert.IsTrue(_vm.IsMag1x);
            Assert.IsFalse(_vm.IsMag2x || _vm.IsMag4x || _vm.IsMag8x);
            Assert.AreEqual("320 * 240", _vm.OutputResolutionText);
            await _vm.OnNextStepClickedAsync();
            var data = (VirtualPaper.IntelligentPanel.Models.SuperResolutionData)(await completion.Task.WaitAsync(TimeSpan.FromSeconds(5)))!;
            Assert.AreEqual(1, data.Magnification); Assert.IsFalse(data.RequiresSuperResolution);
            Assert.AreEqual((320u, 240u), (data.TargetWidth, data.TargetHeight));
            Assert.AreEqual(video, data.UseFrameInterpolation);
            Assert.AreEqual(video ? 60 : (int?)null, data.OutputFrameRate);
            _vm.IsMag4x = true; Assert.IsFalse(_vm.IsMag1x);
            _vm.IsMag1x = true;
            _vm.IsQualityRestoreMode = true;
            completion.Reset();
            await _vm.OnNextStepClickedAsync();
            var restored = (VirtualPaper.IntelligentPanel.Models.SuperResolutionData)(await completion.Task.WaitAsync(TimeSpan.FromSeconds(5)))!;
            Assert.IsTrue(restored.RequiresSuperResolution, "Quality restore must still enhance at the original size.");
            _vm.Clean();
            Assert.IsFalse(_vm.IsMag1x); Assert.IsTrue(_vm.IsMag2x);
            service.Verify(s => s.CanEncodeVideoAsync(320, 240, 60, ".mp4", It.IsAny<CancellationToken>()), Times.Exactly(video ? 2 : 0));
            service.VerifyNoOtherCalls();
        }

        [TestMethod]
        [Description("构造后默认应为 SuperResolution 模式，倍率为 2x")]
        public void Constructor_DefaultState_IsSuperResolutionAnd2x() {
            Assert.IsFalse(_vm.IsQualityRestoreMode);
            Assert.IsTrue(_vm.IsSuperResolutionMode);
            Assert.IsTrue(_vm.IsMag2x);
            Assert.IsFalse(_vm.IsMag4x);
            Assert.AreEqual(2, _vm.SelectedMagnification);
        }

        [TestMethod]
        [Description("构造后 IsNextEnable 应为 false（尚未选择文件）")]
        public void Constructor_DefaultState_IsNextEnableIsFalse() {
            Assert.IsFalse(_vm.IsNextEnable);
        }

        [TestMethod]
        [DataRow(".MP4")]
        [DataRow(".m4v")]
        [DataRow(".mov")]
        [DataRow(".mkv")]
        [DataRow(".avi")]
        [DataRow(".wmv")]
        [DataRow(".asf")]
        [DataRow(".3gp")]
        [DataRow(".3g2")]
        public async Task VideoSource_IsCapturedWithItsOwnTargetAndGpuChoice(string extension) {
            var completion = new VirtualPaper.Common.Utils.ResettableCompletionSource<VirtualPaper.IntelligentPanel.Models.IIntelliData?>();
            _vm.IntelligentCTS = completion;
            SetSourceFile(@"C:\test\video" + extension, 320, 240);
            _vm.SourceFileSize = "1 MB"; _vm.SourceFileExt = extension.ToLowerInvariant();
            _vm.IsMag4x = true;
            await _vm.OnNextStepClickedAsync();
            var data = (VirtualPaper.IntelligentPanel.Models.SuperResolutionData)(await completion.Task.WaitAsync(TimeSpan.FromSeconds(3)))!;
            _vm.Clean();
            Assert.AreEqual(extension.ToLowerInvariant(), data.SourceFileExt);
            Assert.AreEqual(extension.ToLowerInvariant(), data.ResultFileExt);
            Assert.AreEqual(1280u, data.TargetWidth); Assert.AreEqual(960u, data.TargetHeight);
            Assert.IsFalse(data.UseGpu);
            Assert.IsNull(_vm.SourcePreviewPath);
        }

        [TestMethod]
        [DataRow(".mp4")]
        [DataRow(".m4v")]
        [DataRow(".mov")]
        [DataRow(".mkv")]
        [DataRow(".avi")]
        [DataRow(".wmv")]
        [DataRow(".asf")]
        [DataRow(".3gp")]
        [DataRow(".3g2")]
        public void VideoTarget_AcceptsOddDimensionsAndShowsThePaddedOutputForEveryContainer(string extension) {
            _vm.IsQualityRestoreMode = true;
            SetSourceFile("source" + extension, 321, 241);
            Assert.IsTrue(_vm.IsNextEnable);
            Assert.IsFalse(_vm.HasOutputSizeWarning);
            Assert.AreEqual("322 * 242", _vm.OutputResolutionText);
            _vm.IsSuperResolutionMode = true;
            Assert.IsTrue(_vm.IsNextEnable);
            Assert.AreEqual("642 * 482", _vm.OutputResolutionText);
        }

        [TestMethod]
        [DataRow(".mp4", 322u, 242u)]
        [DataRow(".png", 321u, 241u)]
        public async Task OddTarget_KeepsRequestedEnhancementSizeAndReportsTheActualOutput(string extension, uint outputWidth, uint outputHeight) {
            var completion = new VirtualPaper.Common.Utils.ResettableCompletionSource<VirtualPaper.IntelligentPanel.Models.IIntelliData?>();
            _vm.IntelligentCTS = completion;
            _vm.IsQualityRestoreMode = true;
            SetSourceFile("source" + extension, 321, 241);
            await _vm.OnNextStepClickedAsync();
            var data = (VirtualPaper.IntelligentPanel.Models.SuperResolutionData)(await completion.Task.WaitAsync(TimeSpan.FromSeconds(3)))!;
            Assert.AreEqual(321u, data.TargetWidth); Assert.AreEqual(241u, data.TargetHeight);
            Assert.AreEqual((outputWidth, outputHeight), data.OutputSize);
            Assert.AreEqual($"{outputWidth} * {outputHeight}", data.ResultResolution);
            Assert.AreEqual(data.ResultResolution, _vm.OutputResolutionText);
            var item = new VirtualPaper.IntelligentPanel.Models.SuperResolutionTaskItem(data);
            string expectedParameters = string.Format(System.Globalization.CultureInfo.CurrentCulture,
                VirtualPaper.UIComponent.Utils.LanguageUtil.GetI18n(VirtualPaper.Common.Constants.I18n.Intelligent_Enhance_TaskParameters),
                outputWidth, outputHeight,
                VirtualPaper.UIComponent.Utils.LanguageUtil.GetI18n(data.UseGpu
                    ? VirtualPaper.Common.Constants.I18n.Text_On : VirtualPaper.Common.Constants.I18n.Text_Off));
            Assert.AreEqual(expectedParameters, item.ParametersText);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task EightTimes_RequiresGpuAndResetsWhenGpuIsUnchecked(bool acceleration) {
            _vm = new(Mock.Of<IMediaEnhancementService>(), new VirtualPaper.UIComponent.Utils.UiHardwareAccelerationPolicy(acceleration));
            SetSourceFile(@"C:\test\image.png", 320, 240);
            _vm.SourceFileExt = ".png"; _vm.SourceFileSize = "1 MB";
            _vm.IsMag8x = true;
            Assert.AreEqual(acceleration, _vm.IsMag8x);
            Assert.AreEqual(acceleration ? 8 : 2, _vm.SelectedMagnification);
            if (!acceleration) return;
            Assert.AreEqual("2560 * 1920", _vm.OutputResolutionText);
            Assert.IsFalse(_vm.IsMag2x); Assert.IsFalse(_vm.IsMag4x);
            var completion = new VirtualPaper.Common.Utils.ResettableCompletionSource<VirtualPaper.IntelligentPanel.Models.IIntelliData?>();
            _vm.IntelligentCTS = completion;
            await _vm.OnNextStepClickedAsync();
            var data = (VirtualPaper.IntelligentPanel.Models.SuperResolutionData)(await completion.Task.WaitAsync(TimeSpan.FromSeconds(3)))!;
            Assert.AreEqual(8, data.Magnification); Assert.IsTrue(data.UseGpu);
            _vm.UseGpu = false;
            Assert.IsFalse(_vm.CanUse8x); Assert.IsFalse(_vm.IsMag8x); Assert.IsTrue(_vm.IsMag4x);
            Assert.AreEqual("1280 * 960", _vm.OutputResolutionText);
            _vm.UseGpu = true; _vm.IsMag8x = true;
            _vm.Clean();
            Assert.IsTrue(_vm.IsMag2x); Assert.IsFalse(_vm.IsMag8x);
        }

        [TestMethod]
        public void OversizedOutput_DisablesSubmissionAndShowsWarning() {
            _vm = new(Mock.Of<IMediaEnhancementService>(), new VirtualPaper.UIComponent.Utils.UiHardwareAccelerationPolicy(true));
            SetSourceFile(@"C:\test\large.png", 2000, 2000);
            _vm.IsMag8x = true;
            Assert.IsFalse(_vm.IsNextEnable); Assert.IsNull(_vm.OutputResolutionText);
            Assert.IsTrue(_vm.HasOutputSizeWarning);
            _vm.IsMag2x = true;
            Assert.IsTrue(_vm.IsNextEnable); Assert.IsFalse(_vm.HasOutputSizeWarning);
        }

        [TestMethod]
        [DataRow(".mp4")]
        [DataRow(".mkv")]
        [DataRow(".mov")]
        public async Task OversizedVideo_CannotCreateATaskAndLowerScaleRestoresSubmission(string extension) {
            var completion = new VirtualPaper.Common.Utils.ResettableCompletionSource<VirtualPaper.IntelligentPanel.Models.IIntelliData?>();
            _vm.IntelligentCTS = completion;
            SetSourceFile("source" + extension, 3840, 2160);
            Assert.IsTrue(_vm.IsNextEnable); // 2× -> 7680×4320
            _vm.IsMag4x = true; // 4× 超过 8K 编码范围
            Assert.IsFalse(_vm.IsNextEnable);
            Assert.IsTrue(_vm.HasOutputSizeWarning);
            Assert.IsNull(_vm.OutputResolutionText);
            // 无界面测试未初始化 WinUI Localizer，沿用其资源键回退约定
            Assert.AreEqual(string.Format(System.Globalization.CultureInfo.CurrentCulture,
                VirtualPaper.UIComponent.Utils.LanguageUtil.GetI18n("Intelligent_Enhance_VideoOutputLimit"), 8192, 37.748736),
                _vm.OutputSizeWarningText);
            await _vm.OnNextStepClickedAsync();
            Assert.IsFalse(completion.Task.IsCompleted);
            Assert.IsFalse(_vm.IsCheckingVideoEncoder);
            _vm.IsMag2x = true;
            Assert.IsTrue(_vm.IsNextEnable);
            Assert.IsFalse(_vm.HasOutputSizeWarning);
            Assert.AreEqual("7680 * 4320", _vm.OutputResolutionText);
        }

        [TestMethod]
        public void ImageOutput_DoesNotUseTheVideoEncoderSizeLimit() {
            SetSourceFile("source.png", 1920, 1080);
            _vm.IsMag4x = true;
            Assert.IsTrue(_vm.IsNextEnable);
            Assert.IsFalse(_vm.HasOutputSizeWarning);
            Assert.AreEqual("7680 * 4320", _vm.OutputResolutionText);
        }

        [TestMethod]
        public void HighResolutionVideoCpuHint_FollowsTargetAndInferenceChoiceWithoutBlockingSubmission() {
            _vm = new(Mock.Of<IMediaEnhancementService>(), new VirtualPaper.UIComponent.Utils.UiHardwareAccelerationPolicy(true));
            SetSourceFile("source.mp4", 1920, 1080);
            Assert.IsFalse(_vm.HasCpuProcessingHint); // GPU 推理，4K 输出
            _vm.UseGpu = false;
            Assert.IsTrue(_vm.HasCpuProcessingHint);
            Assert.IsTrue(_vm.IsNextEnable);
            _vm.IsQualityRestoreMode = true;
            Assert.IsFalse(_vm.HasCpuProcessingHint); // 输出回到 1080p
            _vm.IsQualityRestoreMode = false;
            Assert.IsTrue(_vm.HasCpuProcessingHint);
            _vm.UseGpu = true;
            Assert.IsFalse(_vm.HasCpuProcessingHint);
            SetSourceFile("source.png", 1920, 1080);
            _vm.UseGpu = false;
            Assert.IsFalse(_vm.HasCpuProcessingHint);
            _vm.Clean();
            Assert.IsFalse(_vm.HasCpuProcessingHint);
        }

        [TestMethod]
        public void HardwareAccelerationDisabled_HighResolutionVideoRemainsAvailableWithCpuHint() {
            _vm = new(Mock.Of<IMediaEnhancementService>(), new VirtualPaper.UIComponent.Utils.UiHardwareAccelerationPolicy(false));
            SetSourceFile("source.mp4", 3840, 2160);
            Assert.IsFalse(_vm.UseGpu);
            Assert.IsTrue(_vm.HasCpuProcessingHint);
            Assert.IsTrue(_vm.IsNextEnable);
            Assert.AreEqual("7680 * 4320", _vm.OutputResolutionText);
        }

        [TestMethod]
        public async Task UnavailableVideoEncoder_DisablesSubmissionWithoutCreatingATask() {
            var completion = new VirtualPaper.Common.Utils.ResettableCompletionSource<VirtualPaper.IntelligentPanel.Models.IIntelliData?>();
            _vm.IntelligentCTS = completion;
            _vm.SetSourceSize(320, 240, 0); // 无效帧率无需调用原生编码器即可判定不支持
            _vm.SourceFilePath = "source.mp4";
            Assert.IsTrue(_vm.IsNextEnable);
            await _vm.OnNextStepClickedAsync();
            Assert.IsFalse(completion.Task.IsCompleted);
            Assert.IsFalse(_vm.IsCheckingVideoEncoder);
            Assert.IsFalse(_vm.IsNextEnable);
            Assert.IsTrue(_vm.HasOutputSizeWarning);
            Assert.AreEqual(VirtualPaper.UIComponent.Utils.LanguageUtil.GetI18n("Intelligent_Enhance_VideoEncoderWarning"), _vm.OutputSizeWarningText);
            _vm.IsMag4x = true;
            Assert.IsFalse(_vm.HasOutputSizeWarning);
            Assert.IsTrue(_vm.IsNextEnable);
            _vm.Clean();
            Assert.IsFalse(_vm.HasOutputSizeWarning);
            Assert.IsFalse(_vm.IsNextEnable);
        }

        // 模式互斥

        [TestMethod]
        [Description("切换到 QualityRestore 模式后，IsSuperResolutionMode 应自动变为 false")]
        public void IsQualityRestoreMode_SetTrue_DisablesSuperResolutionMode() {
            _vm.IsQualityRestoreMode = true;

            Assert.IsTrue(_vm.IsQualityRestoreMode);
            Assert.IsFalse(_vm.IsSuperResolutionMode);
        }

        [TestMethod]
        [Description("切换到 SuperResolution 模式后，IsQualityRestoreMode 应自动变为 false")]
        public void IsSuperResolutionMode_SetTrue_DisablesQualityRestoreMode() {
            _vm.IsQualityRestoreMode = true; // 先切到 QR
            _vm.IsSuperResolutionMode = true;

            Assert.IsTrue(_vm.IsSuperResolutionMode);
            Assert.IsFalse(_vm.IsQualityRestoreMode);
        }

        // 倍率互斥与 SelectedMagnification 同步

        [TestMethod]
        [Description("切换到 4x 后 IsMag2x 应自动变 false，SelectedMagnification 为 4")]
        public void IsMag4x_SetTrue_DisablesMag2xAndSetsSelectedMagnification() {
            _vm.IsMag4x = true;

            Assert.IsTrue(_vm.IsMag4x);
            Assert.IsFalse(_vm.IsMag2x);
            Assert.AreEqual(4, _vm.SelectedMagnification);
        }

        [TestMethod]
        [Description("切换回 2x 后 IsMag4x 应自动变 false，SelectedMagnification 为 2")]
        public void IsMag2x_SetTrue_DisablesMag4xAndSetsSelectedMagnification() {
            _vm.IsMag4x = true; // 先选 4x
            _vm.IsMag2x = true;

            Assert.IsTrue(_vm.IsMag2x);
            Assert.IsFalse(_vm.IsMag4x);
            Assert.AreEqual(2, _vm.SelectedMagnification);
        }

        // OutputResolutionText 计算

        [TestMethod]
        [Description("尺寸为 0 时 OutputResolutionText 应为 null")]
        public void OutputResolutionText_WhenNoSourceSize_IsNull() {
            Assert.IsNull(_vm.OutputResolutionText);
        }

        [TestMethod]
        [Description("SuperResolution 2x 时 OutputResolutionText 应为源尺寸 × 2")]
        public void OutputResolutionText_SuperResolution2x_IsDoubled() {
            SetSourceSize(800, 600);

            Assert.AreEqual("1600 * 1200", _vm.OutputResolutionText);
        }

        [TestMethod]
        [Description("SuperResolution 4x 时 OutputResolutionText 应为源尺寸 × 4")]
        public void OutputResolutionText_SuperResolution4x_IsQuadrupled() {
            SetSourceSize(800, 600);
            _vm.IsMag4x = true;

            Assert.AreEqual("3200 * 2400", _vm.OutputResolutionText);
        }

        [TestMethod]
        [Description("QualityRestore 模式时 OutputResolutionText 应与源尺寸相同")]
        public void OutputResolutionText_QualityRestoreMode_EqualsSourceSize() {
            SetSourceSize(1280, 720);
            _vm.IsQualityRestoreMode = true;

            Assert.AreEqual("1280 * 720", _vm.OutputResolutionText);
        }

        // IsNextEnable 验证逻辑

        [TestMethod]
        [Description("设置了 SourceFilePath 且尺寸有效时 IsNextEnable 应为 true")]
        public void IsNextEnable_WhenFilePathAndSizeSet_IsTrue() {
            SetSourceFile(@"C:\test\img.jpg", 1920, 1080);

            Assert.IsTrue(_vm.IsNextEnable);
        }

        [TestMethod]
        [Description("SourceFilePath 设为 null 时 IsNextEnable 应变为 false")]
        public void IsNextEnable_WhenFilePathClearedToNull_IsFalse() {
            SetSourceFile(@"C:\test\img.jpg", 1920, 1080);
            _vm.SourceFilePath = null;

            Assert.IsFalse(_vm.IsNextEnable);
        }

        // Clean

        [TestMethod]
        [Description("Clean 后所有字段应恢复默认值")]
        public void Clean_ResetsAllFieldsToDefault() {
            SetSourceFile(@"C:\test\img.jpg", 1920, 1080);
            _vm.IsMag4x = true;
            _vm.IsQualityRestoreMode = true;

            _vm.Clean();

            Assert.IsNull(_vm.SourceFilePath);
            Assert.IsNull(_vm.SourceFileSize);
            Assert.IsNull(_vm.SourceFileExt);
            Assert.IsNull(_vm.SourceFileResolution);
            Assert.IsFalse(_vm.IsQualityRestoreMode);
            Assert.IsTrue(_vm.IsSuperResolutionMode);
            Assert.IsTrue(_vm.IsMag2x);
            Assert.IsFalse(_vm.IsMag4x);
            Assert.IsNull(_vm.OutputResolutionText);
            Assert.IsFalse(_vm.IsNextEnable);
        }

        // PropertyChanged 通知

        [TestMethod]
        [Description("切换模式应触发 PropertyChanged")]
        public void IsQualityRestoreMode_SetTrue_RaisesPropertyChanged() {
            var changed = new List<string?>();
            _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            _vm.IsQualityRestoreMode = true;

            Assert.Contains(nameof(_vm.IsQualityRestoreMode), changed);
            Assert.Contains(nameof(_vm.IsSuperResolutionMode), changed);
        }

        [TestMethod]
        [Description("切换倍率应触发 PropertyChanged")]
        public void IsMag4x_SetTrue_RaisesPropertyChanged() {
            var changed = new List<string?>();
            _vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            _vm.IsMag4x = true;

            Assert.Contains(nameof(_vm.IsMag4x), changed);
            Assert.Contains(nameof(_vm.IsMag2x), changed);
        }

        /// <summary>
        /// 注入源图片宽高（通过 internal SetSourceSize），
        /// 并以占位路径触发 OutputResolutionText / IsNextEnable 更新。
        /// </summary>
        private void SetSourceSize(uint width, uint height) {
            _vm.SetSourceSize(width, height);
            _vm.SourceFilePath = @"C:\placeholder\dummy.jpg";
        }

        /// <summary>
        /// 注入源文件路径和宽高，模拟图片已选择后的完整状态。
        /// </summary>
        private void SetSourceFile(string path, uint width, uint height) {
            _vm.SetSourceSize(width, height);
            _vm.SourceFilePath = path;
        }
    }
}
