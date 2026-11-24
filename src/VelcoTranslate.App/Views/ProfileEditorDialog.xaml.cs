using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VelcoTranslate.Core.Caching;
using VelcoTranslate.Core.Models;

namespace VelcoTranslate.App.Views;

public enum ProfileEditorMode
{
    Create = 0,
    RenameOrBind = 1,
    Duplicate = 2
}

public partial class ProfileEditorDialog : Window
{
    private const string UnboundLabel = "Bağlı Değil (All)";

    private readonly ProfileEditorMode _mode;
    private readonly IReadOnlyList<GameProfile> _existingProfiles;
    private readonly string? _excludeProfileId;

    public string ProfileName { get; private set; } = string.Empty;
    public ProfileStarterTemplate SelectedTemplate { get; private set; } = ProfileStarterTemplate.CopyCurrent;
    public string TargetProcessName { get; private set; } = "All";
    public uint HotkeyModifiers { get; private set; }
    public uint HotkeyVk { get; private set; }

    public ProfileEditorDialog(
        ProfileEditorMode mode,
        IReadOnlyList<GameProfile> existingProfiles,
        IEnumerable<string> runningProcessNames,
        string initialName = "",
        string? initialProcessName = null,
        string? excludeProfileId = null,
        uint initialHotkeyModifiers = 0,
        uint initialHotkeyVk = 0)
    {
        InitializeComponent();

        _mode = mode;
        _existingProfiles = existingProfiles ?? Array.Empty<GameProfile>();
        _excludeProfileId = excludeProfileId;
        HotkeyModifiers = initialHotkeyModifiers & 0x7u;
        HotkeyVk = initialHotkeyVk;

        ConfigureModeUi();
        PopulateProcessCombo(runningProcessNames, initialProcessName);
        UpdateHotkeyRecorderDisplay();

        TxtProfileName.Text = initialName ?? string.Empty;
        TxtProfileName.SelectAll();
        Loaded += (_, _) => TxtProfileName.Focus();

        ValidateCurrentInput();
    }

    private void ConfigureModeUi()
    {
        switch (_mode)
        {
            case ProfileEditorMode.Create:
                Title = "Yeni Oyun Profili";
                TxtDialogHeader.Text = "➕ Yeni Oyun Profili Oluştur";
                TxtDialogSubtitle.Text = "Profil adını, başlangıç şablonunu ve otomatik eşleşecek oyun sürecini seçin.";
                PanelStarterTemplate.Visibility = Visibility.Visible;
                BtnConfirm.Content = "Oluştur";
                break;

            case ProfileEditorMode.RenameOrBind:
                Title = "Profili Düzenle / Süreç Bağla";
                TxtDialogHeader.Text = "✏️ Profili Yeniden Adlandır & Süreç Bağla";
                TxtDialogSubtitle.Text = "Profil adını güncelleyin veya oyun .exe sürecini bağlayın/kaldırın.";
                PanelStarterTemplate.Visibility = Visibility.Collapsed;
                BtnConfirm.Content = "Kaydet";
                break;

            case ProfileEditorMode.Duplicate:
                Title = "Profili Kopyala";
                TxtDialogHeader.Text = "📋 Profili Kopyala";
                TxtDialogSubtitle.Text = "Mevcut profilin tüm ROI, görünüm ve filtre ayarları kopyalanır (API anahtarları kopyalanmaz).";
                PanelStarterTemplate.Visibility = Visibility.Collapsed;
                BtnConfirm.Content = "Kopyala";
                break;
        }
    }

    private void PopulateProcessCombo(IEnumerable<string> runningProcessNames, string? initialProcessName)
    {
        CmbProcessBinding.Items.Clear();
        CmbProcessBinding.Items.Add(UnboundLabel);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (runningProcessNames != null)
        {
            foreach (string raw in runningProcessNames)
            {
                string norm = GameProfileManager.NormalizeProcessName(raw);
                if (norm.Equals("All", StringComparison.OrdinalIgnoreCase)) continue;
                if (norm.Equals("VelcoTranslate.App", StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.Add(norm))
                {
                    CmbProcessBinding.Items.Add($"{norm}.exe");
                }
            }
        }

        string initialNorm = GameProfileManager.NormalizeProcessName(initialProcessName);
        if (initialNorm.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            CmbProcessBinding.SelectedIndex = 0;
        }
        else
        {
            string display = $"{initialNorm}.exe";
            if (!seen.Contains(initialNorm))
            {
                CmbProcessBinding.Items.Add(display);
            }
            CmbProcessBinding.Text = display;
        }
    }

    private void OnProfileNameChanged(object sender, TextChangedEventArgs e)
    {
        ValidateCurrentInput();
    }

    private bool ValidateCurrentInput()
    {
        var result = GameProfileManager.ValidateProfileName(
            TxtProfileName.Text,
            _existingProfiles,
            _excludeProfileId);

        if (!result.IsValid)
        {
            TxtValidationError.Text = result.ErrorMessage ?? "Geçersiz profil adı.";
            TxtValidationError.Visibility = Visibility.Visible;
            BtnConfirm.IsEnabled = false;
            return false;
        }

        TxtValidationError.Text = string.Empty;
        TxtValidationError.Visibility = Visibility.Collapsed;
        BtnConfirm.IsEnabled = true;
        return true;
    }

    private void OnConfirmClicked(object sender, RoutedEventArgs e)
    {
        if (!ValidateCurrentInput())
            return;

        ProfileName = TxtProfileName.Text.Trim();

        if (_mode == ProfileEditorMode.Create &&
            CmbStarterTemplate.SelectedItem is ComboBoxItem cbi &&
            Enum.TryParse<ProfileStarterTemplate>(cbi.Tag?.ToString(), out var template))
        {
            SelectedTemplate = template;
        }

        string rawProc = CmbProcessBinding.Text?.Trim() ?? string.Empty;
        TargetProcessName = GameProfileManager.NormalizeProcessName(rawProc);

        DialogResult = true;
        Close();
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void UpdateHotkeyRecorderDisplay()
    {
        if (TxtHotkeyRecorder == null) return;
        string display = GameProfileManager.FormatHotkeyDisplay(HotkeyModifiers, HotkeyVk);
        TxtHotkeyRecorder.Text = display;
        TxtHotkeyRecorder.Foreground = HotkeyVk != 0
            ? new SolidColorBrush(Color.FromRgb(0, 229, 255))
            : new SolidColorBrush(Color.FromRgb(143, 155, 179));
    }

    private void OnHotkeyGotFocus(object sender, RoutedEventArgs e)
    {
        TxtHotkeyRecorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0, 229, 255));
        TxtHotkeyRecorder.Text = HotkeyVk != 0
            ? $"{GameProfileManager.FormatHotkeyDisplay(HotkeyModifiers, HotkeyVk)}  (yeni tuşa basın...)"
            : "Tuşa basın ve kaydedin...";
    }

    private void OnHotkeyLostFocus(object sender, RoutedEventArgs e)
    {
        TxtHotkeyRecorder.BorderBrush = new SolidColorBrush(Color.FromRgb(45, 58, 79));
        UpdateHotkeyRecorderDisplay();
    }

    private void OnHotkeyPreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.None) return;

        // Wait for a non-modifier key while user holds Ctrl/Alt/Shift
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        uint mods = 0;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods |= 1u;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods |= 2u;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods |= 4u;

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        var validation = GameProfileManager.ValidateProfileHotkey(mods, vk, _existingProfiles, _excludeProfileId);

        if (!validation.IsValid)
        {
            TxtHotkeyValidationError.Text = validation.ErrorMessage ?? "Geçersiz kısayol tuşu.";
            TxtHotkeyValidationError.Visibility = Visibility.Visible;
            return;
        }

        HotkeyModifiers = mods;
        HotkeyVk = vk;
        TxtHotkeyValidationError.Text = string.Empty;
        TxtHotkeyValidationError.Visibility = Visibility.Collapsed;
        UpdateHotkeyRecorderDisplay();
    }

    private void OnClearHotkeyClicked(object sender, RoutedEventArgs e)
    {
        HotkeyModifiers = 0;
        HotkeyVk = 0;
        TxtHotkeyValidationError.Text = string.Empty;
        TxtHotkeyValidationError.Visibility = Visibility.Collapsed;
        UpdateHotkeyRecorderDisplay();
    }
}
