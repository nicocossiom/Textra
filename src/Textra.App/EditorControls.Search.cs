using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Textra.App;

internal sealed partial class EditorControls
{
    private readonly WrapPanel _search = new() { Margin = new Thickness(6, 2), IsVisible = false };
    private readonly TextBox _find = Field("FindText"), _replacement = Field("ReplaceText");
    private readonly StackPanel _replaceRow = Row();
    private readonly CheckBox _case = new() { Content = "Aa", MinHeight = 28 };
    private readonly TextBlock _count = new() { Margin = new Thickness(5, 0), VerticalAlignment = VerticalAlignment.Center };
    private int _request;

    private void PrepareSearch()
    {
        _find.PlaceholderText = L.T("Common_Search");
        _replacement.PlaceholderText = L.T("Editor_Replace");
        Label(_find, L.T("Common_Search"));
        Label(_replacement, L.T("Editor_Replace"));
        Label(_case, L.T("Editor_Case"));
        _find.TextChanged += (_, _) => Find("first");
        _case.IsCheckedChanged += (_, _) => Find("first");
        _search.Children.Add(_find);
        _search.Children.Add(_case);
        _search.Children.Add(_count);
        _search.Children.Add(Tool("FindPrevious", "↑", L.T("Editor_Previous"), () => Find("previous")));
        _search.Children.Add(Tool("FindNext", "↓", L.T("Common_Next"), () => Find("next")));
        _search.Children.Add(Tool("ShowReplace", "↔", L.T("Editor_Replace"), () => _replaceRow.IsVisible = !_replaceRow.IsVisible));
        _search.Children.Add(Tool("CloseFind", "×", L.T("Common_Close"), () => CloseSearch(true)));
        _replaceRow.Children.Add(_replacement);
        _replaceRow.Children.Add(Tool("ReplaceOne", L.T("Editor_Replace"), L.T("Editor_Replace"), () => Find("replace")));
        _replaceRow.Children.Add(Tool("ReplaceAll", L.T("Editor_All"), L.T("Editor_All"), () => Find("all")));
        _search.Children.Add(_replaceRow);
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) CloseSearch(true);
            else if (e.Key == Key.Enter) Find(_replacement.IsFocused ? "replace" : e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "previous" : "next");
            else return;
            e.Handled = true;
        };
    }

    internal void Search(bool replace)
    {
        if (_group.Topic == null) return;
        _search.IsVisible = true;
        _replaceRow.IsVisible = replace;
        _find.Focus();
        _find.SelectAll();
        Find("first");
    }

    private void CloseSearch(bool focus)
    {
        _request++;
        _search.IsVisible = false;
        if (focus) Invoke(view => view.Focus());
    }

    private void Find(string action)
    {
        if (!_search.IsVisible) return;
        var request = ++_request;
        var query = _find.Text ?? "";
        if (query.Length == 0) { _count.Text = ""; return; }
        var args = new FindRequest(query, _replacement.Text ?? "", action, _case.IsChecked == true);
        _ = _shell.Try(async () =>
        {
            var result = await _group.Editor.Find(args);
            if (request == _request) _count.Text = result;
        });
    }
}
