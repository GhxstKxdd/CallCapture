using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace CallCapture;

/// <summary>
/// Experimental local signal only: reports sustained audio output belonging to a Zoom process.
/// This does not know Zoom Phone call state and can also observe other Zoom audio.
/// </summary>
internal sealed class ZoomAudioActivityDetector
{
    private const float ActivityThreshold = 0.003f;

    public bool HasZoomAudioActivity()
    {
        using var enumerator = new MMDeviceEnumerator();
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var sessions = device.AudioSessionManager.Sessions;

        for (var i = 0; i < sessions.Count; i++)
        {
            var session = sessions[i];
            try
            {
                if (session.State != AudioSessionState.AudioSessionStateActive) continue;

                var processId = session.GetProcessID;
                if (processId == 0) continue;
                using var process = Process.GetProcessById((int)processId);
                if (!process.ProcessName.StartsWith("Zoom", StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    if (session.AudioMeterInformation.MasterPeakValue >= ActivityThreshold) return true;
                }
                catch (NotSupportedException) { }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            catch (System.Runtime.InteropServices.COMException) { }
            finally
            {
                session.Dispose();
            }
        }

        return false;
    }
}
