using Avalonia.Platform.Storage;
using v2rayN.Desktop.Manager;
using v2rayN.Desktop.Views;

namespace v2rayN.Desktop.Common;

internal class UI
{
    private static readonly string caption = Global.AppName;

    public static async Task<ButtonResult> ShowYesNo(string msg)
    {
        Window? owner = null;
        try
        {
            owner = WindowDialog.TryGetOwnerWindow();
        }
        catch
        {
            // No open window yet
        }

        var box = new MessageBoxDialog(caption, msg);
        if (owner is not { IsVisible: true })
        {
            box.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            box.ShowInTaskbar = true;
            var tcs = new TaskCompletionSource<ButtonResult>();
            box.Closed += (_, _) => tcs.TrySetResult(box.Result);
            box.Show();
            box.Activate();
            return await tcs.Task;
        }

        var result = await box.ShowDialog<ButtonResult>(owner);
        return result == ButtonResult.Yes ? ButtonResult.Yes : ButtonResult.No;
    }

    public static async Task<string?> OpenFileDialog()
    {
        var sp = GetStorageProvider();
        if (sp is null)
        {
            return null;
        }

        // Start async operation to open the dialog.
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.All, FilePickerFileTypes.ImagePng]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public static async Task<string?> SaveFileDialog()
    {
        var sp = GetStorageProvider();
        if (sp is null)
        {
            return null;
        }

        // Start async operation to open the dialog.
        var files = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
        {
        });

        return files?.TryGetLocalPath();
    }

    private static IStorageProvider? GetStorageProvider()
    {
        var owner = WindowDialog.TryGetOwnerWindow();
        var topLevel = TopLevel.GetTopLevel(owner);
        return topLevel?.StorageProvider;
    }
}
