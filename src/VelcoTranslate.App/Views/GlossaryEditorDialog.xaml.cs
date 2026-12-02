using System;
using System.Linq;
using System.Windows;
using VelcoTranslate.Core.Models;
using VelcoTranslate.Core.Text;

namespace VelcoTranslate.App.Views;

public partial class GlossaryEditorDialog : Window
{
    private readonly GameProfile _profile;
    private readonly GameGlossary _glossary;

    public GlossaryEditorDialog(GameProfile profile, GameGlossary glossary)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _glossary = glossary ?? throw new ArgumentNullException(nameof(glossary));
        InitializeComponent();
        TxtTitle.Text = $"📖 Sözlük — {_profile.GameName}";
        RefreshTerms();
    }

    private void RefreshTerms()
    {
        LstTerms.Items.Clear();
        foreach (var kvp in _profile.GlossaryTerms.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            LstTerms.Items.Add($"{kvp.Key}  →  {kvp.Value}");
        }
    }

    private void OnAddClicked(object sender, RoutedEventArgs e)
    {
        string orig = TxtOriginal.Text.Trim();
        string trans = TxtReplacement.Text.Trim();
        if (string.IsNullOrWhiteSpace(orig)) return;

        string target = string.IsNullOrWhiteSpace(trans) ? orig : trans;
        _profile.GlossaryTerms[orig] = target;
        _glossary.AddOrUpdateTerm(orig, target);
        TxtOriginal.Clear();
        TxtReplacement.Clear();
        RefreshTerms();
    }

    private void OnDeleteClicked(object sender, RoutedEventArgs e)
    {
        if (LstTerms.SelectedItem is string line)
        {
            int arrowIndex = line.IndexOf("  →  ", StringComparison.Ordinal);
            if (arrowIndex > 0)
            {
                string key = line[..arrowIndex];
                _profile.GlossaryTerms.Remove(key);
                _glossary.RemoveTerm(key);
                RefreshTerms();
            }
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
