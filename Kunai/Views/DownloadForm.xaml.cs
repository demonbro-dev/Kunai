using System.Globalization;
using Kunai.Infrastructure;
using Kunai.Localization;
using Kunai.Models;
using Kunai.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Kunai.Views;

/// <summary>One editor for a new batch or a single inactive mission.</summary>
public sealed partial class DownloadForm : ContentDialog
{
    private readonly IDownloadService _downloads = App.Services.GetRequiredService<IDownloadService>();
    private readonly AppSettings _settings = App.Services.GetRequiredService<ISettingsService>().Current;
    private readonly DownloadMission? _mission;
    private readonly List<string> _urls = [];
    private CancellationTokenSource? _preview;
    private DownloadOptions? _options;
    private string? _suggestedName;
    private string? _originalHeaders;
    private HeaderPreset? _selectedPreset;

    internal IReadOnlyList<string> Urls => _urls;

    internal DownloadForm(XamlRoot root, string links, string folder, DownloadMission? mission = null)
    {
        _mission = mission;
        InitializeComponent();
        XamlRoot = root;
        Title = Loc.Get(mission is null ? "NewDialog_Title" : "Form_Edit");
        CloseButtonText = Loc.Get("NewDialog_Cancel");
        LinksLabel.Text = Loc.Get("NewDialog_Hint");
        Links.PlaceholderText = Loc.Get("NewDialog_Placeholder");
        Links.Text = links;
        FileNameBox.Header = Loc.Get("Details_FileName");
        Folder.Header = Loc.Get("Details_Path");
        Folder.Text = folder;
        Browse.Content = Loc.Get("NewDialog_Browse");
        Categorize.IsChecked = mission is null && _settings.CategorizeDownloads;
        HeadersPanel.Header = Loc.Get("NewDialog_Headers");
        AutomationProperties.SetName(HeadersBox, Loc.Get("NewDialog_Headers"));
        HeadersHint.Text = Loc.Get(mission is null ? "NewDialog_HeadersHint" : "Form_EditHeadersHint");
        HeadersBox.PlaceholderText = Loc.Get("NewDialog_HeadersExample");
        BuildPresetMenu();

        if (mission is not null)
        {
            SourcePanel.Visibility = Categorize.Visibility = Visibility.Collapsed;
            FileNameBox.Text = mission.FileName;
            if (mission.FromBrowser)
            {
                HeadersPanel.Visibility = Visibility.Collapsed;
            }
            Speed.Text = mission.SpeedLimitBytesPerSecond == 0 ? string.Empty
                : (mission.SpeedLimitBytesPerSecond / 1024).ToString(CultureInfo.InvariantCulture);
            StartTime.Text = LocalTime(mission.StartAt);
            PauseTime.Text = LocalTime(mission.PauseAt);
            ExpectedHash.Text = mission.ExpectedSha256;
            OptionsPanel.IsExpanded = mission.SpeedLimitBytesPerSecond > 0 || mission.StartAt is not null
                || mission.PauseAt is not null || mission.ExpectedSha256.Length != 0;
        }

        Links.TextChanged += (_, _) => UpdateLinks();
        FileNameBox.TextChanged += (_, _) =>
        {
            InvalidatePreview();
            UpdateCategory();
        };
        HeadersBox.TextChanged += (_, _) =>
        {
            InvalidatePreview();
            if (string.IsNullOrWhiteSpace(HeadersBox.Text))
            {
                _selectedPreset = null;
            }
            UpdateNameHint();
            UpdatePresetNotice();
        };
        Folder.TextChanged += (_, _) => InvalidatePreview();
        Categorize.Checked += (_, _) => InvalidatePreview();
        Categorize.Unchecked += (_, _) => InvalidatePreview();
        StartTime.TextChanged += (_, _) => UpdateSubmitLabel();
        Closing += (_, _) => _preview?.Cancel();
        PrimaryButtonClick += OnSubmit;
        UpdateLinks();
        UpdateSubmitLabel();
    }

    internal static async Task<EditResult> EditAsync(XamlRoot root, DownloadMission mission)
    {
        var form = new DownloadForm(root, mission.SourceUri, Path.GetDirectoryName(mission.TargetPath) ?? string.Empty, mission);
        if (!mission.FromBrowser && mission.ProtectedHeaders is { } blob)
        {
            try
            {
                var restored = await MissionHeaders.RestoreAsync(blob);
                form.HeadersBox.Text = restored.ToHeaderText();
                form._originalHeaders = form.HeadersBox.Text;
            }
            catch (Exception)
            {
                form.HeadersPanel.IsExpanded = true;
                form.ShowError("Form_RestoreError");
            }
        }

        while (await form.PromptAsync() is { } options)
        {
            var result = await form._downloads.EditMissionAsync(mission, options);
            if (result is EditResult.Saved or EditResult.Busy)
            {
                return result;
            }

            form.ShowError(result switch
            {
                EditResult.Conflict => "Form_Conflict",
                EditResult.StorageError => "Form_StorageError",
                _ => "Form_Invalid",
            });
        }

        return EditResult.Invalid;
    }

    internal async Task<DownloadOptions?> PromptAsync()
    {
        _options = null;
        return await ShowAsync() == ContentDialogResult.Primary ? _options : null;
    }

    private static string LocalTime(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString(DownloadOptionInput.Timestamp, CultureInfo.InvariantCulture) ?? string.Empty;

    private void UpdateSubmitLabel() =>
        PrimaryButtonText = Loc.Get(_mission is not null ? "Form_Save"
            : string.IsNullOrWhiteSpace(StartTime.Text) ? "NewDialog_Start" : "Form_Schedule");

    private void UpdateLinks()
    {
        InvalidatePreview();
        _urls.Clear();
        _urls.AddRange(NewDownloadDialog.ParseLinks(Links.Text));
        // A scoped preset can be selected explicitly and then the user may paste more
        // links. Never turn it into a batch-wide credential for a different origin.
        if (_selectedPreset is { } preset && !CanUsePreset(preset))
        {
            HeadersBox.Text = string.Empty;
            HeadersPanel.IsExpanded = true;
        }
        bool batch = _urls.Count > 1;
        ExpectedHash.Visibility = FileNameBox.Visibility = batch ? Visibility.Collapsed : Visibility.Visible;
        PreviewButton.IsEnabled = _preview is null && _urls.Count == 1;
        OptionsPanel.Header = Loc.Get(batch ? "Form_BatchOptions" : "Form_Options");
        UpdatePresetNotice();
        UpdateNameHint();
    }

    private void UpdateNameHint() =>
        SetSuggestion(_urls.Count == 1 ? DownloadService.SanitizeFileName(new Uri(_urls[0]).LocalPath) : null);

    // A placeholder keeps the user in control of whether to lock in a name or let the
    // server's Content-Disposition request a different one at actual download time.
    private void SetSuggestion(string? name)
    {
        _suggestedName = name is not null && DownloadOptions.IsValidFileName(name) ? name : null;
        FileNameBox.PlaceholderText = _suggestedName ?? Loc.Get("NewDialog_AutoName");
        UpdateCategory();
    }

    private void UpdateCategory()
    {
        var label = Loc.Get("NewDialog_Categorize");
        var name = FileNameBox.Text.Length == 0 ? _suggestedName : FileNameBox.Text;
        if (_urls.Count == 1 && name is not null && DownloadOptions.CategoryFor(name) is { } category)
        {
            label += $" ({category})";
        }
        Categorize.Content = label;
    }

    private bool CanUsePreset(HeaderPreset preset) =>
        preset.Origin.Length == 0 || (_urls.Count > 0
            && _urls.All(link => HeaderPreset.Match(_settings, new Uri(link)) == preset));

    private void BuildPresetMenu()
    {
        if (_settings.HeaderPresets.Count == 0)
        {
            PresetPicker.Visibility = Visibility.Collapsed;
            return;
        }

        var menu = new MenuFlyout();
        foreach (var preset in _settings.HeaderPresets)
        {
            var item = new MenuFlyoutItem { Text = $"{preset.Name} · {preset.ScopeLabel}" };
            menu.Opening += (_, _) => item.IsEnabled = CanUsePreset(preset);
            item.Click += async (_, _) =>
            {
                IsPrimaryButtonEnabled = PresetPicker.IsEnabled = HeadersBox.IsEnabled = false;
                try
                {
                    var text = await preset.ReadAsync();
                    if (IsLoaded && CanUsePreset(preset))
                    {
                        _selectedPreset = preset;
                        HeadersBox.Text = text;
                    }
                }
                catch (Exception)
                {
                    ShowError("Form_PresetError");
                }
                finally
                {
                    IsPrimaryButtonEnabled = PresetPicker.IsEnabled = HeadersBox.IsEnabled = true;
                }
            };
            menu.Items.Add(item);
        }
        PresetPicker.Flyout = menu;
    }

    private void UpdatePresetNotice()
    {
        string? notice = null;
        if (_mission is null && string.IsNullOrWhiteSpace(HeadersBox.Text))
        {
            if (_urls.Count == 1 && HeaderPreset.Match(_settings, new Uri(_urls[0])) is { } preset)
            {
                notice = Loc.Format("Form_AutoPreset", preset.Name);
            }
            else if (_urls.Count > 1 && _settings.HeaderPresets.Any(p => p.Origin.Length > 0))
            {
                notice = Loc.Get("Form_AutoBatch");
            }
        }

        PresetNotice.Text = notice ?? string.Empty;
        PresetNotice.Visibility = notice is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnBrowse(object sender, RoutedEventArgs args)
    {
        try
        {
            var picker = WinUIEx.WindowExtensions.CreateFolderPicker(App.Window);
            picker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
            picker.FileTypeFilter.Add("*");
            if (await picker.PickSingleFolderAsync() is { } picked)
            {
                Folder.Text = picked.Path;
            }
        }
        catch (Exception)
        {
            ShowError("NewDialog_FolderError");
        }
    }

    private void InvalidatePreview()
    {
        _preview?.Cancel();
        PreviewResult.IsOpen = FormError.IsOpen = false;
    }

    private async void OnPreview(object sender, RoutedEventArgs args)
    {
        if (_urls.Count != 1 || _preview is not null)
        {
            return;
        }

        using var pending = new CancellationTokenSource();
        _preview = pending;
        var link = _urls[0];
        PreviewButton.IsEnabled = false;
        PreviewProgress.Visibility = Visibility.Visible;
        PreviewResult.IsOpen = FormError.IsOpen = false;
        try
        {
            if (await ReadDestinationAsync() is not { } options || pending.IsCancellationRequested)
            {
                return;
            }

            var preview = await _downloads.PreviewAsync(link, options, pending.Token);
            pending.Token.ThrowIfCancellationRequested();
            SetSuggestion(preview.FileName);
            var unknown = Loc.Get("Form_Unknown");
            var lowSpace = preview.FreeBytes is long free && preview.TotalBytes > free;
            PreviewResult.Title = preview.FileName;
            PreviewResult.Message = Loc.Format("Form_PreviewDetails",
                preview.TotalBytes > 0 ? DownloadMission.FormatBytes(preview.TotalBytes) : unknown,
                Loc.Get(preview.SupportsResume ? "Mission_Resumable" : "Mission_NotResumable"),
                preview.FreeBytes is long space ? DownloadMission.FormatBytes(space) : unknown);
            PreviewResult.Severity = lowSpace ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
            if (lowSpace)
            {
                PreviewResult.Message += "\n" + Loc.Get("Form_LowSpace");
            }
            PreviewResult.IsOpen = true;
        }
        catch (Exception)
        {
            if (IsLoaded && !pending.IsCancellationRequested)
            {
                ShowError("Form_PreviewError");
            }
        }
        finally
        {
            _preview = null;
            PreviewProgress.Visibility = Visibility.Collapsed;
            PreviewButton.IsEnabled = _urls.Count == 1;
        }
    }

    private async Task<DownloadOptions?> ReadDestinationAsync()
    {
        if (_urls.Count == 0)
        {
            ShowError("Status_NoValidUrls");
            return null;
        }

        string? name = _urls.Count == 1 && FileNameBox.Text.Length > 0 ? FileNameBox.Text : null;
        if ((_mission is not null && name is null) || (name is not null && !DownloadOptions.IsValidFileName(name)))
        {
            ShowError("NewDialog_NameError");
            return null;
        }

        var folder = Environment.ExpandEnvironmentVariables(Folder.Text.Trim());
        if (!Path.IsPathFullyQualified(folder))
        {
            ShowError("NewDialog_FolderError");
            return null;
        }

        if (!MissionHeaders.TryParse(HeadersBox.Text, out var headers, out var line))
        {
            HeadersPanel.IsExpanded = true;
            ShowError("NewDialog_HeadersInvalid", line);
            return null;
        }

        var options = new DownloadOptions(folder, name, Categorize.IsChecked == true);
        try
        {
            var blob = HeadersBox.Text == _originalHeaders ? _mission?.ProtectedHeaders : await headers.ProtectAsync();
            return options with { ProtectedHeaders = blob };
        }
        catch (Exception)
        {
            ShowError("NewDialog_HeadersProtectionFailed");
            return null;
        }
    }

    private async void OnSubmit(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Cancel = true;
        try
        {
            _preview?.Cancel();
            if (!DownloadOptionInput.TrySpeed(Speed.Text, out var speed))
            {
                OptionsPanel.IsExpanded = true;
                ShowError("Form_InvalidSpeed");
                return;
            }

            var hash = _urls.Count == 1 ? ExpectedHash.Text.Trim() : string.Empty;
            if (!DownloadOptionInput.IsValidHash(hash))
            {
                OptionsPanel.IsExpanded = true;
                ShowError("Form_InvalidHash");
                return;
            }

            var now = DateTimeOffset.Now;
            if (!DownloadOptionInput.TryTime(StartTime.Text, now, out var start)
                || !DownloadOptionInput.TryTime(PauseTime.Text, now, out var pause)
                || pause <= start)
            {
                OptionsPanel.IsExpanded = true;
                ShowError("Form_InvalidSchedule");
                return;
            }

            if (await ReadDestinationAsync() is { } options)
            {
                _options = options with
                {
                    ExpectedSha256 = hash.ToLowerInvariant(),
                    SpeedLimitBytesPerSecond = speed,
                    StartAt = start,
                    PauseAt = pause,
                };
                args.Cancel = false;
            }
        }
        catch (Exception)
        {
            ShowError("Form_Invalid");
        }
        finally
        {
            deferral.Complete();
        }
    }

    internal void ShowError(string key, params object[] args)
    {
        FormError.Message = Loc.Format(key, args);
        FormError.IsOpen = true;
        FormError.StartBringIntoView();
    }
}
