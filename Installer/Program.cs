using NAudio.CoreAudioApi;
using System.Diagnostics;
using System.Net.Http;

namespace BtAudioMixer.Installer
{
    internal static class Program
    {
        private const string AppFolderName = "BtAudioMixer";
        private const string VbCableDownloadUrl = "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack45.zip";
        private static readonly string[] CableNameKeywords = { "cable", "virtual audio cable" };

        [STAThread]
        private static void Main(string[] args)
        {
            string installDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", AppFolderName);

            bool uninstall = args.Contains("-uninstall", StringComparer.OrdinalIgnoreCase);

            try
            {
                if (uninstall)
                {
                    RunUninstall(installDir);
                    System.Windows.Forms.MessageBox.Show(
                        "Bluetooth Audio Mixer has been uninstalled.",
                        "Uninstall Complete",
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Information);
                }
                else
                {
                    RunInstall(installDir);
                    System.Windows.Forms.MessageBox.Show(
                        "Bluetooth Audio Mixer is installed.\n\nLaunch it from the Start Menu (search \"Bluetooth Audio Mixer\") — not from this folder.",
                        "Install Complete",
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(
                    $"Setup failed:\n\n{ex.Message}",
                    "Setup Error",
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Error);
            }
        }

        private static void RunInstall(string installDir)
        {
            string payloadDir = AppContext.BaseDirectory;
            string appPayloadDir = Path.Combine(payloadDir, "App");

            if (!Directory.Exists(appPayloadDir))
            {
                throw new InvalidOperationException($"Setup payload not found at '{appPayloadDir}'. This installer must be run from its extracted folder, alongside the 'App' and 'Tools' subfolders.");
            }

            Directory.CreateDirectory(installDir);
            CopyDirectory(appPayloadDir, installDir);

            string scriptPath = Path.Combine(installDir, "SparsePackage", "Register-SparsePackage.ps1");
            string makeAppx = Path.Combine(payloadDir, "Tools", "makeappx.exe");
            string signTool = Path.Combine(payloadDir, "Tools", "signtool.exe");

            RunPowerShellScript(scriptPath,
                $"-ExeDir \"{installDir}\" -MakeAppxPath \"{makeAppx}\" -SignToolPath \"{signTool}\"");

            EnsureVirtualCable();
        }

        private static void EnsureVirtualCable()
        {
            if (HasVirtualCable())
            {
                return;
            }

            var result = System.Windows.Forms.MessageBox.Show(
                "Bluetooth Audio Mixer needs a virtual audio cable so the phone's audio has somewhere silent to land — " +
                "none was detected on this PC.\n\n" +
                "Download and run VB-CABLE's installer now? It's free, from vb-audio.com, and opens its own setup window " +
                "so you can review and accept their license yourself.",
                "Virtual Audio Cable Needed",
                System.Windows.Forms.MessageBoxButtons.YesNo,
                System.Windows.Forms.MessageBoxIcon.Question);

            if (result != System.Windows.Forms.DialogResult.Yes)
            {
                return;
            }

            try
            {
                string zipPath = Path.Combine(Path.GetTempPath(), "VBCABLE_Driver_Pack.zip");
                string extractDir = Path.Combine(Path.GetTempPath(), "VBCABLE_Driver_Pack");

                using (var http = new HttpClient())
                using (var stream = http.GetStreamAsync(VbCableDownloadUrl).GetAwaiter().GetResult())
                using (var fileStream = File.Create(zipPath))
                {
                    stream.CopyTo(fileStream);
                }

                if (Directory.Exists(extractDir))
                {
                    Directory.Delete(extractDir, recursive: true);
                }

                System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, extractDir);

                string? setupExe = Directory.GetFiles(extractDir, "VBCABLE_Setup_x64.exe", SearchOption.AllDirectories).FirstOrDefault()
                    ?? Directory.GetFiles(extractDir, "VBCABLE_Setup.exe", SearchOption.AllDirectories).FirstOrDefault();

                if (setupExe is null)
                {
                    throw new InvalidOperationException("VB-CABLE's installer executable wasn't found inside the downloaded package.");
                }

                using var process = Process.Start(new ProcessStartInfo(setupExe) { UseShellExecute = true })
                    ?? throw new InvalidOperationException("Could not start the VB-CABLE installer.");
                process.WaitForExit();
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show(
                    $"Could not download or run the VB-CABLE installer automatically:\n\n{ex.Message}\n\n" +
                    "You can install one yourself later from vb-audio.com/Cable.",
                    "Virtual Cable Setup Failed",
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning);
            }
        }

        private static bool HasVirtualCable()
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                if (CableNameKeywords.Any(k => device.FriendlyName.Contains(k, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return false;
        }

        private static void RunUninstall(string installDir)
        {
            string scriptPath = Path.Combine(installDir, "SparsePackage", "Unregister-SparsePackage.ps1");
            if (File.Exists(scriptPath))
            {
                RunPowerShellScript(scriptPath, string.Empty);
            }

            if (Directory.Exists(installDir))
            {
                Directory.Delete(installDir, recursive: true);
            }
        }

        private static void RunPowerShellScript(string scriptPath, string arguments)
        {
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" {arguments}")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("Could not start PowerShell.");

            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? output : error);
            }
        }

        private static void CopyDirectory(string sourceDir, string destinationDir)
        {
            foreach (var dirPath in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(dirPath.Replace(sourceDir, destinationDir));
            }

            foreach (var filePath in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                File.Copy(filePath, filePath.Replace(sourceDir, destinationDir), overwrite: true);
            }
        }
    }
}
