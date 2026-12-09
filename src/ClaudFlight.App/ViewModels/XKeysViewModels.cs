using ClaudFlight.Core.XKeys;

namespace ClaudFlight.App.ViewModels;

/// <summary>One key on the X-keys tab's grid: its label and what it's set to send.</summary>
public sealed class XKeysKeyViewModel(XKeysKeySetting setting) : ObservableBase
{
    private bool _isSelected;
    private string? _error;

    public XKeysKeySetting Setting { get; } = setting;

    public string Label => XKeysLayout.Label(Setting.Id);

    public string Summary => XKeysLayout.Describe(Setting);

    /// <summary>Why the key's setting can't be written, or null.</summary>
    public string? Error
    {
        get => _error;
        private set { if (SetField(ref _error, value)) Raise(nameof(HasError)); }
    }

    public bool HasError => _error is not null;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    /// <summary>Re-checks the setting after it (or another key's) changed: all is every key on both layers.</summary>
    public void Refresh(IReadOnlyList<XKeysKeySetting> all)
    {
        Error = XKeysLayout.Problem(Setting, all);
        Raise(nameof(Summary));
    }
}
