using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace AetheriumForge.App.Controls;

/// <summary>
/// A button that asks before it acts: a click opens a flyout with <see cref="Message"/>, a default "Cancel" and the confirm button
/// (<see cref="ConfirmText"/>, styled as danger when <see cref="IsDestructive"/>, never as the accent). Only the confirm button runs
/// <see cref="ConfirmCommand"/>. Use it for small inline confirmations; bigger choices use a dialog.
/// </summary>
public sealed class ConfirmFlyout : Button
{
    /// <summary>Defines the <see cref="Message"/> property.</summary>
    public static readonly StyledProperty<string?> MessageProperty = AvaloniaProperty.Register<ConfirmFlyout, string?>(nameof(Message));

    /// <summary>Defines the <see cref="ConfirmText"/> property.</summary>
    public static readonly StyledProperty<string> ConfirmTextProperty = AvaloniaProperty.Register<ConfirmFlyout, string>(nameof(ConfirmText), "Confirm");

    /// <summary>Defines the <see cref="ConfirmCommand"/> property.</summary>
    public static readonly StyledProperty<ICommand?> ConfirmCommandProperty = AvaloniaProperty.Register<ConfirmFlyout, ICommand?>(nameof(ConfirmCommand));

    /// <summary>Defines the <see cref="ConfirmCommandParameter"/> property.</summary>
    public static readonly StyledProperty<object?> ConfirmCommandParameterProperty = AvaloniaProperty.Register<ConfirmFlyout, object?>(nameof(ConfirmCommandParameter));

    /// <summary>Defines the <see cref="IsDestructive"/> property.</summary>
    public static readonly StyledProperty<bool> IsDestructiveProperty = AvaloniaProperty.Register<ConfirmFlyout, bool>(nameof(IsDestructive), true);

    /// <summary>Gets or sets the question shown in the flyout.</summary>
    public string? Message
    {
        get => GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    /// <summary>Gets or sets the confirm button's text.</summary>
    public string ConfirmText
    {
        get => GetValue(ConfirmTextProperty);
        set => SetValue(ConfirmTextProperty, value);
    }

    /// <summary>Gets or sets the command run on confirm. The button is disabled while it cannot execute.</summary>
    public ICommand? ConfirmCommand
    {
        get => GetValue(ConfirmCommandProperty);
        set => SetValue(ConfirmCommandProperty, value);
    }

    /// <summary>Gets or sets the parameter of <see cref="ConfirmCommand"/>.</summary>
    public object? ConfirmCommandParameter
    {
        get => GetValue(ConfirmCommandParameterProperty);
        set => SetValue(ConfirmCommandParameterProperty, value);
    }

    /// <summary>Gets or sets a value indicating whether the confirm button uses the danger style (default <see langword="true"/>).</summary>
    public bool IsDestructive
    {
        get => GetValue(IsDestructiveProperty);
        set => SetValue(IsDestructiveProperty, value);
    }

    /// <inheritdoc />
    protected override Type StyleKeyOverride => typeof(Button);

    /// <inheritdoc />
    /// <remarks>Combines the control's own <c>IsEnabled</c> with <see cref="ConfirmCommand"/>'s <c>CanExecute</c>, so a page binding can still disable it.</remarks>
    protected override bool IsEnabledCore => base.IsEnabledCore && (ConfirmCommand?.CanExecute(ConfirmCommandParameter) ?? true);

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Subscribe(ConfirmCommand);
        UpdateIsEffectivelyEnabled();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        // Views are recreated on every navigation while page commands live in singletons: never let a command keep this button alive.
        Unsubscribe(ConfirmCommand);
        base.OnDetachedFromVisualTree(e);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == ConfirmCommandProperty && this.IsAttachedToVisualTree())
        {
            Unsubscribe(change.GetOldValue<ICommand?>());
            Subscribe(change.GetNewValue<ICommand?>());
        }

        if (change.Property == ConfirmCommandProperty || change.Property == ConfirmCommandParameterProperty)
        {
            UpdateIsEffectivelyEnabled();
        }
    }

    /// <inheritdoc />
    protected override void OnClick()
    {
        base.OnClick();
        var cancel = new Button { Content = "Cancel", IsDefault = true, IsCancel = true, MinWidth = 80 };
        var confirm = new Button { Content = ConfirmText, MinWidth = 80 };
        if (IsDestructive)
        {
            confirm.Classes.Add("danger");
        }

        var flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = new StackPanel
            {
                Spacing = 12,
                MaxWidth = 320,
                Children =
                {
                    new TextBlock { Text = Message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancel, confirm },
                    },
                },
            },
        };
        cancel.Click += (_, _) => flyout.Hide();
        confirm.Click += (_, _) =>
        {
            flyout.Hide();
            if (ConfirmCommand is { } command && command.CanExecute(ConfirmCommandParameter))
            {
                command.Execute(ConfirmCommandParameter);
            }
        };
        flyout.ShowAt(this);
    }

    private void Subscribe(ICommand? command)
    {
        if (command is not null)
        {
            command.CanExecuteChanged += OnCanExecuteChanged;
        }
    }

    private void Unsubscribe(ICommand? command)
    {
        if (command is not null)
        {
            command.CanExecuteChanged -= OnCanExecuteChanged;
        }
    }

    private void OnCanExecuteChanged(object? sender, EventArgs e) => UpdateIsEffectivelyEnabled();
}
