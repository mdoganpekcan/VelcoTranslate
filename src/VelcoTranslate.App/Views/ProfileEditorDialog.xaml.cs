using System.Windows;
using System.Windows.Controls;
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

    public ProfileEditorDialog(
        ProfileEditorMode mode,
        IReadOnlyList<GameProfile> existingProfiles,
        IEnumerable<string> runningProcessNames,
        string initialName = "",
        string? initialProcessName = null,
        string? excludeProfileId = null)
    {
        InitializeComponent();

        _mode = mode;
        _existingProfiles = existingProfiles ?? Array.Empty<GameProfile>();
        _excludeProfileId = excludeProfileId;

        ConfigureModeUi();
        PopulateProcessCombo(runningProcessNames, initialProcessName);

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
}
