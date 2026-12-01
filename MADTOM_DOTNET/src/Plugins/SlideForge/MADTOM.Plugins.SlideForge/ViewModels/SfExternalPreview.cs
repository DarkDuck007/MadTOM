using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace MADTOM.Plugins.SlideForge.ViewModels;

internal static class SfExternalPreview
{
    public static Task OpenBytesAsync(byte[] bytes, string fileName) =>
        OpenAsync("preview" + Path.GetExtension(fileName), file => File.WriteAllBytesAsync(file, bytes));

    public static Task OpenPageAsync(Bitmap bitmap, int page) =>
        OpenAsync($"preview-page-{page}.png", file => Task.Run(() => bitmap.Save(file, PngBitmapEncoderOptions.Default)));

    private static async Task OpenAsync(string fileName, System.Func<string, Task> save)
    {
        // Keep each export in its own directory. The viewer may read it after launch returns.
        string directory = Directory.CreateTempSubdirectory("madtom-slideforge-").FullName;
        string file = Path.Combine(directory, fileName);
        await save(file);
        using var process = Process.Start(new ProcessStartInfo { FileName = file, UseShellExecute = true });
    }
}
