using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using TranscribeCppSharp.UI.Models;
using TranscribeCppSharp.UI.Services;
using TranscribeCppSharp.UI.ViewModels;
using TranscribeCppSharp.UI.Views;
using TranscribeCppSharp.Voiceprint;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace TranscribeCppSharp.UI.Tests;

[Collection("UiGlobalState")]
public sealed class VoicesViewLayoutTests
{
    [AvaloniaFact]
    public async Task GuidedVoiceSectionsAreVisibleInOrderWithoutHorizontalOverflow()
    {
        using var scope = new UiSettingsScope();
        var viewModel = new VoicesViewModel(new LayoutVoiceprintService());
        viewModel.ModelPath = "/models/speaker.onnx";
        await viewModel.RefreshCommand.ExecuteAsync(null);
        var view = new VoicesView { DataContext = viewModel };
        var window = new Window { Content = view, Width = 1100, Height = 1200 };
        window.Show();
        window.UpdateLayout();

        Control Find(string id) => view.GetLogicalDescendants()
            .OfType<Control>()
            .First(control => AutomationProperties.GetAutomationId(control) == id);
        Control model = Find("voices-model");
        Control enroll = Find("voices-enrollment");
        Control current = Find("voices-current");
        Control profiles = Find("voices-profiles");

        Assert.True(model.IsEffectivelyVisible);
        Assert.True(enroll.IsEffectivelyVisible);
        Assert.True(current.IsEffectivelyVisible);
        Assert.True(profiles.IsEffectivelyVisible);
        Assert.True(model.Bounds.Height > 0 && enroll.Bounds.Height > 0 && current.Bounds.Height > 0);
        Assert.True(model.Bounds.Y < enroll.Bounds.Y);
        Assert.True(enroll.Bounds.Y < current.Bounds.Y);
        Assert.True(current.Bounds.Y < profiles.Bounds.Y);
        Assert.True(view.Bounds.Width <= window.Bounds.Width);
        Assert.Contains(view.GetLogicalDescendants().OfType<Control>(), control =>
            AutomationProperties.GetAutomationId(control) == "voices-remove-person-1");
    }

    [AvaloniaFact]
    public async Task BackendPickerShowsTheOptionLabelInsteadOfTheRecordToString()
    {
        using var scope = new UiSettingsScope();
        var viewModel = new VoicesViewModel(new LayoutVoiceprintService());
        var view = new VoicesView { DataContext = viewModel };
        var window = new Window { Content = view, Width = 1100, Height = 1200 };
        window.Show();
        window.UpdateLayout();

        viewModel.SelectedBackendOption = viewModel.BackendOptions
            .Single(option => option.Value == VoiceprintBackend.ReDimNet);
        window.UpdateLayout();

        ComboBox picker = view.GetLogicalDescendants()
            .OfType<ComboBox>()
            .First(control => AutomationProperties.GetAutomationId(control) == "voices-model-backend");
        string shown = string.Join(
            " | ",
            picker.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text));

        Assert.Contains("ReDimNet2-B6", shown);
        Assert.DoesNotContain("VoiceprintBackendOption", shown);
    }

    private sealed class LayoutVoiceprintService : IVoiceprintService
    {
        public Task<IReadOnlyList<VoiceprintProfile>> LoadProfilesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<VoiceprintProfile>>(
                [new VoiceprintProfile("person-1", "Alice", 1, DateTimeOffset.UnixEpoch)]);

        public Task<bool> HasStoredDataAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<VoiceprintProfile> EnrollFileAsync(
            string displayName, string audioPath, VoiceprintSettings settings, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<VoiceprintProfile> EnrollSpeakerAsync(
            TranscriptionResult result, string audioPath, int speakerId, string displayName,
            VoiceprintSettings settings, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<VoiceprintProfile> IdentifyUnknownAsync(
            string unknownId, string displayName, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<VoiceResolutionResult> ResolveAsync(
            TranscriptionResult result, string audioPath, VoiceprintSettings settings,
            IProgress<string>? progress = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task RemoveProfileAsync(string personId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ClearAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
