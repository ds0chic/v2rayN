using CliWrap;
using CliWrap.Exceptions;
using Microsoft.Win32;

namespace ServiceLib.Common;

[SupportedOSPlatform("windows")]
internal static class WindowsUtils
{
    private static readonly string _tag = "WindowsUtils";

    public static void RegWriteValue(string path, string name, object value)
    {
        RegistryKey? regKey = null;
        try
        {
            regKey = Registry.CurrentUser.CreateSubKey(path);
            if (value.ToString().IsNullOrEmpty())
            {
                regKey?.DeleteValue(name, false);
            }
            else
            {
                regKey?.SetValue(name, value);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            regKey?.Close();
        }
    }

    public static Guid GetTunDeviceGuid(string deviceName)
    {
        return new Guid(MD5.HashData(Encoding.UTF8.GetBytes(deviceName)));
    }

    public static async Task<bool> IsTunDevicePresent(string tunName)
    {
        try
        {
            var guid = GetTunDeviceGuid(tunName);
            var pnpUtilPath = @"C:\Windows\System32\pnputil.exe";
            var arg = $$""" /enum-devices /instanceid "SWD\Wintun\{{{guid}}}" """;

            var output = await Utils.GetCliWrapOutput(pnpUtilPath, arg);
            return output?.Contains(guid.ToString(), StringComparison.OrdinalIgnoreCase) ?? false;
        }
        catch
        {
            return false;
        }
    }

    public static async Task RemoveTunDevice()
    {
        const int errorNoSuchDevInst = unchecked((int)0xE000020B); // SetupAPI ERROR_NO_SUCH_DEVINST
        var tunNameList = new List<string> { "wintunsingbox_tun", "xray_tun" };
        foreach (var tunName in tunNameList)
        {
            try
            {
                var guid = GetTunDeviceGuid(tunName);
                var pnpUtilPath = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
                var deviceId = $@"SWD\Wintun\{guid:B}";

                await Cli.Wrap(pnpUtilPath)
                    .WithArguments(["/remove-device", deviceId])
                    .ExecuteAsync();

                var stopTime = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < stopTime)
                {
                    if (!await IsTunDevicePresent(tunName))
                    {
                        break;
                    }
                    await Task.Delay(200);
                }

                if (await IsTunDevicePresent(tunName))
                {
                    Logging.SaveLog($"TUN device {tunName} still present after removal");
                }
            }
            catch (CommandExecutionException ex) when (ex.ExitCode == errorNoSuchDevInst)
            {
                // Both cores are checked, so one of the devices may already be absent.
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
            }
        }
    }
}
