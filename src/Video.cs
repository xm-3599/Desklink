using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.Sockets;

namespace Desklink
{
    // The encoder has no network listener. Its only output is a pipe to the paired TLS connection.
    internal sealed class VideoStream : IDisposable
    {
        readonly Process encoder;
        readonly TcpClient client;
        public readonly Rectangle SourceBounds;
        public DateTime LastWrite;

        public static string FindEncoder()
        {
            string folders = AppDomain.CurrentDomain.BaseDirectory + ";" + Environment.GetEnvironmentVariable("PATH");
            foreach (string entry in folders.Split(';'))
            {
                string dir = entry.Trim().Trim('"');
                if (dir.Length < 3 || dir[1] != ':' || (dir[2] != '\\' && dir[2] != '/')) continue;
                try
                {
                    string file = Path.Combine(dir, "ffmpeg.exe");
                    if (File.Exists(file)) return file;
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        public VideoStream(string file, Rectangle b, string quality, int fps, bool dxgi, string codec, TcpClient connection)
        {
            SourceBounds = b;
            int limit = quality == "sharp" ? 1920 : quality == "light" ? 960 : 1440;
            double scale = Math.Min(1, (double)limit / Math.Max(b.Width,b.Height));
            int w = Math.Max(2, (int)Math.Round(b.Width * scale / 2) * 2);
            int h = Math.Max(2, (int)Math.Round(b.Height * scale / 2) * 2);
            int kbps = quality == "sharp" ? 8500 : quality == "light" ? 2500 : 5000;
            if (fps >= 60) kbps = kbps * (fps + 60) / 80;
            // Keep Intel capture, conversion, resizing and encoding on the same D3D11 adapter.
            // The other paths also accept desktops and drivers without shared GPU surfaces.
            string scaleFilter = "scale=" + w + ":" + h + ":flags=fast_bilinear";
            string input;
            if (dxgi)
            {
                string filter = codec == "qsv"
                    ? "hwmap=derive_device=qsv,vpp_qsv=w=" + w + ":h=" + h + ":format=nv12"
                    : "hwdownload,format=bgra," + scaleFilter;
                input = "-filter_complex ddagrab=output_idx=0:draw_mouse=1:framerate=" + fps + "," + filter;
            }
            else
            {
                input = string.Format(CultureInfo.InvariantCulture,
                    "-f gdigrab -framerate {0} -draw_mouse 1 -offset_x {1} -offset_y {2} -video_size {3}x{4} -i desktop -vf ",
                    fps,b.Left,b.Top,b.Width,b.Height) + scaleFilter;
            }
            string encoderArgs;
            switch (codec)
            {
                case "qsv": encoderArgs = "-c:v h264_qsv -preset veryfast -async_depth 1 -look_ahead 0"; break;
                case "nvenc": encoderArgs = "-pix_fmt nv12 -c:v h264_nvenc -preset p1 -tune ull -zerolatency 1"; break;
                default: encoderArgs = "-pix_fmt yuv420p -c:v libx264 -preset ultrafast -tune zerolatency -threads 4"; break;
            }
            string args = "-nostdin -hide_banner -loglevel error " + input + " -an " + encoderArgs
                + string.Format(CultureInfo.InvariantCulture,
                    " -profile:v baseline -g {0} -bf 0 -b:v {1}k -maxrate {1}k -bufsize {2}k " +
                    "-enc_time_base 1:1000 -vsync 0 -flush_packets 1 -flvflags no_duration_filesize -f flv pipe:1",
                    Math.Max(1,fps/2),kbps,kbps/2);
            client = connection;
            LastWrite = DateTime.UtcNow;
            var info = new ProcessStartInfo(file,args) {
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true
            };
            encoder = Process.Start(info);
            try { encoder.BeginErrorReadLine(); }
            catch { Dispose(); throw; }
        }
        public Stream Output { get { return encoder.StandardOutput.BaseStream; } }
        public void Stop()
        {
            client.Close();
            try { if (!encoder.HasExited) encoder.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        public void Dispose() { Stop(); encoder.Dispose(); }
    }
}
