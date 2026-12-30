using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Layout;

namespace Textra.App;

internal sealed partial class EditorControls
{
    private readonly WrapPanel _details = new() { Margin = new Thickness(8, 2, 8, 4), IsVisible = false };
    private string? _topic;
    private readonly TextBox _owner = Field("TopicOwner");
    private readonly ContentControl _status = new(), _people = new(), _keywords = new(), _conditions = new(), _versions = new(), _visibility = new();
    private string _savedOwner = "";
    private Button _statusButton = null!, _peopleButton = null!, _keywordsButton = null!, _conditionsButton = null!, _versionsButton = null!, _visibilityButton = null!;
    private TextBlock _keywordsText = null!, _versionsText = null!;
    private PathIcon _conditionIcon = null!, _visibilityIcon = null!;
    private string _currentStatus = "", _keywordsLabel = "";
    private bool _currentHidden;
    private (string Value, string Name)[] _currentStatuses = [];
    private string[] _currentPeople = [], _currentKeywords = [];

    private static TextBox Field(string name) => new()
    {
        Name = name, Width = 128, Padding = new Thickness(5, 3), MinHeight = 28, FontSize = 12
    };

    private void Properties(JsonElement message)
    {
        var info = message.GetProperty("info");
        var topic = Text(message, "topic");
        var changed = topic != _topic;
        _topic = topic;
        if (changed) CloseSearch(false);
        _details.IsVisible = info.ValueKind == JsonValueKind.Object;
        if (!_details.IsVisible) return;
        _currentStatuses = info.GetProperty("statuses").EnumerateArray()
            .Select(x => (Text(x, "value"), Text(x, "name"))).ToArray();
        _currentStatus = Text(info, "status");
        var status = _currentStatuses.FirstOrDefault(x => x.Value == _currentStatus, _currentStatuses[0]);
        _currentPeople = info.GetProperty("people").EnumerateArray().Select(p => p.GetString()!).ToArray();
        _currentHidden = info.GetProperty("hidden").GetBoolean();
        var editions = Text(info, "editions");
        var history = Text(info, "history");
        if (changed || !_owner.IsKeyboardFocusWithin)
        {
            _savedOwner = Text(info, "owner");
            _owner.Text = _savedOwner;
        }
        _owner.PlaceholderText = Text(info, "ownerLabel");
        Label(_owner, Text(info, "ownerTitle"));

        _currentKeywords = info.GetProperty("keywords").EnumerateArray().Select(k => k.GetString()!).ToArray();
        _keywordsLabel = Text(info, "keywordsLabel");
        _keywordsText.Text = _currentKeywords.Length == 0
            ? _keywordsLabel
            : _currentKeywords[0] + (_currentKeywords.Length > 1 ? $" +{_currentKeywords.Length - 1}" : "");
        Label(_keywordsButton, _currentKeywords.Length == 0 ? Text(info, "keywordsTitle") : string.Join(", ", _currentKeywords));

        _statusButton.Content = status.Name + " ▾";
        Label(_statusButton, Text(info, "statusTitle"));

        Label(_peopleButton, Text(info, "ownerTitle"));
        _peopleButton.IsVisible = _currentPeople.Length > 0;

        _conditionsButton.Content = editions.Length == 0 ? _conditionIcon : editions;
        Label(_conditionsButton, Text(info, "editionsTitle"));
        _conditionsButton.Opacity = info.GetProperty("excluded").GetBoolean() ? 0.55 : 1;

        _versionsText.Text = history;
        Label(_versionsButton, Text(info, "historyTitle"));
        _versionsButton.IsVisible = history.Length != 0;

        _visibilityIcon.Data = Ui.Icon(_currentHidden ? "Hidden" : "View");
        Label(_visibilityButton, Text(info, "visibility"));
    }

    private void PrepareDetails()
    {
        void Update(TopicChanges delta)
        {
            if (_topic is { } topic) Invoke(view => view.UpdateDetails(topic, delta), false);
        }
        _keywordsText = new TextBlock { MaxWidth = 142, TextTrimming = TextTrimming.CharacterEllipsis };
        _keywordsButton = Tool("TopicKeywords", _keywordsText, "", () =>
        {
            var topic = _topic;
            var words = _currentKeywords;
            var tokens = new TokenBox(words, _ => [], _keywordsLabel) { Width = 320 };
            var flyout = new Flyout { Content = tokens, Placement = PlacementMode.BottomEdgeAlignedLeft };
            flyout.Opened += (_, _) => tokens.FocusInput();
            flyout.Closed += (_, _) =>
            {
                tokens.CommitPending();
                if (topic == _topic && !tokens.Tokens.SequenceEqual(words)) Update(new(Keywords: tokens.Tokens));
            };
            flyout.ShowAt(_keywords);
        });
        _keywords.Content = _keywordsButton;

        _statusButton = Tool("TopicStatus", "", "", () =>
        {
            var menu = new ContextMenu();
            foreach (var (value, name) in _currentStatuses)
                menu.Items.Add(Ui.Entry(name, value == _currentStatus ? "Check" : null, () => Update(new(Status: value))));
            menu.Open(_status);
        });
        _status.Content = _statusButton;

        _peopleButton = Tool("TopicPeople", "▾", "", () =>
        {
            var menu = new ContextMenu();
            foreach (var person in _currentPeople)
                menu.Items.Add(Ui.Entry(person, null, () => { _owner.Text = person; Update(new(Owner: person)); }));
            menu.Open(_people);
        });
        _peopleButton.IsVisible = false;
        _people.Content = _peopleButton;

        _conditionIcon = Ui.Render("Condition");
        _conditionsButton = Tool("TopicConditions", _conditionIcon, "", () => Invoke(view => view.EditConditions()));
        _conditionsButton.MaxWidth = 160;
        _conditions.Content = _conditionsButton;

        _versionsText = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var versionsContent = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 5,
            Children = { Ui.Render("History", "small"), _versionsText }
        };
        _versionsButton = Tool("TopicHistory", versionsContent, "", () => Invoke(view => view.ShowHistory()));
        _versionsButton.IsVisible = false;
        _versions.Content = _versionsButton;

        _visibilityIcon = Ui.Render("View");
        _visibilityButton = Tool("TopicVisibility", _visibilityIcon, "", () => Update(new(Hidden: !_currentHidden)));
        _visibility.Content = _visibilityButton;

        _owner.Classes.Add("bare");
        _owner.Width = 108;
        var person = Row();
        person.Children.Add(Ui.Render("Person", "small muted"));
        person.Children.Add(_owner);
        person.Children.Add(_people);
        foreach (var part in new Control[] { _status, person, _keywords, _conditions, _versions, _visibility })
        {
            part.Margin = new Thickness(2, 1);
            part.VerticalAlignment = VerticalAlignment.Center;
            _details.Children.Add(part);
        }
        void Commit()
        {
            var owner = _owner.Text?.Trim() ?? "";
            if (_topic == null || _savedOwner == owner) return;
            _savedOwner = owner;
            var topic = _topic;
            Invoke(view => view.UpdateDetails(topic, new(Owner: owner)), false);
        }
        _owner.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            if (e.Key == Key.Escape) _owner.Text = _savedOwner;
            else Commit();
            _group.Editor.Control.Focus();
        };
        _owner.LostFocus += (_, _) => Commit();
    }
}
