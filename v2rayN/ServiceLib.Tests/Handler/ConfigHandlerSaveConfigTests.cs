using System.Text.Json;
using ServiceLib.Handler.Data;

namespace ServiceLib.Tests.Handler;

public class ConfigHandlerSaveConfigTests
{
    [Test]
    public async Task WriteConfigFileAsync_ParallelWrites_CompleteAndLeaveValidJson()
    {
        var dir = Path.Combine(Path.GetTempPath(), "v2rayN-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var resPath = Path.Combine(dir, "guiNConfig.json");
        try
        {
            var payload = new string('x', 2000);
            var writes = Enumerable.Range(0, 50)
                .Select(i => ConfigTextHandler.WriteConfigFileAsync(resPath, $$"""{"index":{{i}},"payload":"{{payload}}"}"""))
                .ToArray();

            await Task.WhenAll(writes);

            var index = JsonDocument.Parse(await File.ReadAllTextAsync(resPath)).RootElement.GetProperty("index").GetInt32();
            await (index is >= 0 and < 50).Should().BeTrue();
            await File.Exists(resPath + "_temp").Should().BeFalse();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
