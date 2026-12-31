using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LukaDownloader.App.ViewModels;

public sealed class SidebarItemViewModel : INotifyPropertyChanged
{
    private string _label = string.Empty;
    private int _count;

    public string Key { get; init; } = string.Empty;
    public string Icon { get; init; } = string.Empty;
    public bool IsQueue { get; init; }

    public string Label
    {
        get => _label;
        set { _label = value; OnPropertyChanged(); }
    }

    public int Count
    {
        get => _count;
        set { _count = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}
