using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MFAAvalonia.Helper;
using MFAAvalonia.ViewModels;
using SukiUI.Dialogs;
using System;

namespace MFAAvalonia.ViewModels.UsersControls;

/// <summary>
/// P-164：分组「重命名 / 新建分组」共用的单字段输入框。
/// 校验规则全部交给 <see cref="TaskGroupNamingLogic"/>，这里只决定是提示还是关窗。
/// </summary>
public partial class TaskGroupNameDialogViewModel : ViewModelBase
{
    [ObservableProperty] private string? _name;

    /// <summary>名字不可用（空 / 超长）时显示提示，用户一改就清掉。</summary>
    [ObservableProperty] private bool _hasError;

    public ISukiDialog Dialog { get; }

    private readonly string? _currentName;
    private readonly Action<string>? _onConfirm;

    public TaskGroupNameDialogViewModel(
        ISukiDialog dialog,
        string? initialName,
        string? currentName,
        Action<string>? onConfirm)
    {
        Dialog = dialog;
        _name = initialName;
        _currentName = currentName;
        _onConfirm = onConfirm;
    }

    partial void OnNameChanged(string? value) => HasError = false;

    [RelayCommand]
    private void Save()
    {
        var name = TaskGroupNamingLogic.Normalize(Name);

        // 超长按「拒绝」处理，不静默截断：截断会把两个不同的名字悄悄并成一组，用户看不出原因。
        if (string.IsNullOrEmpty(name) || name.Length > TaskGroupNamingLogic.MaxGroupNameLength)
        {
            HasError = true;
            return;
        }

        HasError = false;
        Dialog.Dismiss();

        // 等于原名 ⇒ 什么都没改：不动分组覆盖，也不落盘。
        if (TaskGroupNamingLogic.SameGroup(name, _currentName))
            return;

        _onConfirm?.Invoke(name);
    }

    [RelayCommand]
    private void Cancel() => Dialog.Dismiss();
}
