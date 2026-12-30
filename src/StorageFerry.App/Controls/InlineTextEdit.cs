// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace StorageFerry.App.Controls;

/// <summary>
/// Text in a list that is edited in place (window Settings: the name of a folder group, the name and the file of
/// a managed file). Outside editing it is plain text that wraps like <c>Cell.Text</c>; while editing it is a field on
/// one line. Editing starts with a click on the text of the selected row (so also with a double-click) or with F2
/// (<see cref="BeginEditInRow"/>) and ends with Enter or with a click anywhere outside the field; Tab goes on to the next
/// text of the row. Esc ends it too and puts back the text from before. As in the other fields of the window, the text
/// is passed on while typing – the settings themselves are saved only by Save.
/// </summary>
[TemplatePart(Name = EditorPartName, Type = typeof(TextBox))]
public sealed class InlineTextEdit : Control
{
    private const string EditorPartName = "PART_Editor";

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(InlineTextEdit),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnShownTextChanged));

    /// <summary>Text shown outside editing when it differs from <see cref="Text"/>, e.g. "(no name)" for an empty name.</summary>
    public static readonly DependencyProperty DisplayTextProperty = DependencyProperty.Register(
        nameof(DisplayText),
        typeof(string),
        typeof(InlineTextEdit),
        new PropertyMetadata(null, OnShownTextChanged));

    private static readonly DependencyPropertyKey ShownTextPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(ShownText),
        typeof(string),
        typeof(InlineTextEdit),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ShownTextProperty = ShownTextPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey IsEditingPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsEditing),
        typeof(bool),
        typeof(InlineTextEdit),
        new PropertyMetadata(false));

    public static readonly DependencyProperty IsEditingProperty = IsEditingPropertyKey.DependencyProperty;

    private TextBox? _editor;
    private Window? _window;
    private string _textBeforeEdit = string.Empty;
    private bool _pressedOnSelectedRow;
    private bool _ending;

    static InlineTextEdit()
    {
        FocusableProperty.OverrideMetadata(typeof(InlineTextEdit), new FrameworkPropertyMetadata(false));
    }

    public InlineTextEdit()
    {
        // A row that leaves the list (removed, another tab) or gets another item ends the editing with the text as it is.
        Unloaded += (_, _) => EndEdit(cancel: false, moveFocus: false);
        DataContextChanged += (_, _) => EndEdit(cancel: false, moveFocus: false);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public string? DisplayText
    {
        get => (string?)GetValue(DisplayTextProperty);
        set => SetValue(DisplayTextProperty, value);
    }

    /// <summary>Text shown outside editing: <see cref="DisplayText"/>, or <see cref="Text"/> without it.</summary>
    public string ShownText => (string)GetValue(ShownTextProperty);

    public bool IsEditing => (bool)GetValue(IsEditingProperty);

    /// <summary>
    /// Starts editing a text of a row of the list: the one in the given column, or the first text of the row. False
    /// when the row is not shown (yet) or has no text to edit. F2 uses the current column of the selected row.
    /// </summary>
    public static bool BeginEditInRow(DataGrid grid, object? item, DataGridColumn? column)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (item is null || grid.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row)
            return false;

        var edit = column?.GetCellContent(row) is { } content ? Descendants(content).FirstOrDefault() : null;
        edit ??= Descendants(row).FirstOrDefault();
        if (edit is null)
            return false;

        edit.BeginEdit();
        return edit.IsEditing;
    }

    /// <summary>Shows the field with the whole text selected and puts the cursor into it.</summary>
    public void BeginEdit()
    {
        if (IsEditing || _editor is null || !IsEnabled)
            return;

        _textBeforeEdit = Text ?? string.Empty;
        SetValue(IsEditingPropertyKey, true);

        // A click anywhere in the window outside the field ends the editing, also on a place that takes no focus.
        _window = Window.GetWindow(this);
        if (_window is not null)
            _window.PreviewMouseDown += OnWindowPreviewMouseDown;

        _editor.Focus();
        _editor.SelectAll();
    }

    public override void OnApplyTemplate()
    {
        if (_editor is not null)
        {
            _editor.PreviewKeyDown -= OnEditorPreviewKeyDown;
            _editor.LostKeyboardFocus -= OnEditorLostKeyboardFocus;
        }

        base.OnApplyTemplate();

        _editor = GetTemplateChild(EditorPartName) as TextBox;
        if (_editor is not null)
        {
            _editor.PreviewKeyDown += OnEditorPreviewKeyDown;
            _editor.LostKeyboardFocus += OnEditorLostKeyboardFocus;
        }
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);

        // The first click selects the row (the list does it); a click on the text of the selected row edits it.
        _pressedOnSelectedRow = !IsEditing && (FindAncestor<DataGridRow>(this)?.IsSelected ?? true);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        // Only a release over this text comes here. Not handled: the list ends its own handling of the click
        // (selection by dragging) with the same event.
        var start = _pressedOnSelectedRow;
        _pressedOnSelectedRow = false;
        if (start)
            BeginEdit();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);

        // Pressed here and released elsewhere: no editing, and not later either.
        _pressedOnSelectedRow = false;
    }

    private void OnEditorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                EndEdit(cancel: false, moveFocus: true);
                e.Handled = true;
                break;

            case Key.Escape:
                // Only the editing is cancelled; Esc outside editing cancels the whole window.
                EndEdit(cancel: true, moveFocus: true);
                e.Handled = true;
                break;

            case Key.Tab when NextInRow(backwards: (Keyboard.Modifiers & ModifierKeys.Shift) != 0) is { } next:
                EndEdit(cancel: false, moveFocus: false);
                next.BeginEdit();
                e.Handled = true;
                break;
        }
    }

    private void OnEditorLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // The focus went on elsewhere in the window (Tab, a shortcut key): the editing ends with the text as it is.
        // The menu of the field, another window or a window put in the background keep it going.
        if (e.NewFocus is DependencyObject next
            && !IsWithin(next, _editor)
            && PresentationSource.FromDependencyObject(next) is { } source
            && ReferenceEquals(source, PresentationSource.FromVisual(this)))
        {
            EndEdit(cancel: false, moveFocus: false);
        }
    }

    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && IsWithin(source, _editor))
            return;

        EndEdit(cancel: false, moveFocus: true);
    }

    private void EndEdit(bool cancel, bool moveFocus)
    {
        if (!IsEditing || _ending)
            return;

        _ending = true;
        try
        {
            if (cancel)
                SetCurrentValue(TextProperty, _textBeforeEdit);

            // The keyboard stays in the list: the cell takes the focus before the field disappears.
            if (moveFocus && _editor is { IsKeyboardFocusWithin: true })
                FindAncestor<DataGridCell>(this)?.Focus();

            SetValue(IsEditingPropertyKey, false);

            if (_window is not null)
            {
                _window.PreviewMouseDown -= OnWindowPreviewMouseDown;
                _window = null;
            }
        }
        finally
        {
            _ending = false;
        }
    }

    private InlineTextEdit? NextInRow(bool backwards)
    {
        if (FindAncestor<DataGridRow>(this) is not { } row)
            return null;

        var texts = Descendants(row).ToList();
        var index = texts.IndexOf(this) + (backwards ? -1 : 1);
        return index >= 0 && index < texts.Count ? texts[index] : null;
    }

    private static void OnShownTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var edit = (InlineTextEdit)d;
        edit.SetValue(ShownTextPropertyKey, edit.DisplayText ?? edit.Text ?? string.Empty);
    }

    private static IEnumerable<InlineTextEdit> Descendants(DependencyObject parent)
    {
        if (parent is InlineTextEdit self)
        {
            yield return self;
            yield break;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            foreach (var edit in Descendants(VisualTreeHelper.GetChild(parent, i)))
                yield return edit;
        }
    }

    private static T? FindAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        for (var current = ParentOf(element); current is not null; current = ParentOf(current))
        {
            if (current is T match)
                return match;
        }
        return null;
    }

    private static bool IsWithin(DependencyObject element, DependencyObject? container)
    {
        for (DependencyObject? current = element; current is not null; current = ParentOf(current))
        {
            if (ReferenceEquals(current, container))
                return true;
        }
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
}
