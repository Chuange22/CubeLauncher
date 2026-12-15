using CommunityToolkit.Mvvm.ComponentModel;
using CubeLauncher.App.ViewModels;

namespace CubeLauncher.App.Services;

/// <summary>主窗口内的模态对话层（不开新窗口）：Current != null 时显示。</summary>
public sealed partial class DialogService : ObservableObject
{
    [ObservableProperty] private object? _current;

    public bool IsOpen => Current is not null;

    partial void OnCurrentChanged(object? value) => OnPropertyChanged(nameof(IsOpen));

    public void Show(object dialog) => Current = dialog;

    public void Close() => Current = null;

    public Task<bool> ConfirmAsync(string title, string message)
    {
        var vm = new ConfirmDialogViewModel(this, title, message, showCancel: true);
        Show(vm);
        return vm.Task;
    }

    public async Task AlertAsync(string title, string message)
    {
        var vm = new ConfirmDialogViewModel(this, title, message, showCancel: false);
        Show(vm);
        await vm.Task;
    }

    public Task<string?> InputAsync(string title, string prompt, string initial = "")
    {
        var vm = new TextInputDialogViewModel(this, title, prompt, initial);
        Show(vm);
        return vm.Task;
    }

    public Task ShowLongTextAsync(string title, string text)
    {
        var vm = new ScrollTextDialogViewModel(this, title, text);
        Show(vm);
        return vm.Task;
    }
}
