using System;
using System.Runtime.InteropServices;
using System.Text;

namespace SharedCommunication
{
    internal enum CopyDataSendStatus { Delivered, Rejected, Failed }
    internal struct CopyDataSendResult { public CopyDataSendStatus Status; public int Win32Error; }

    internal static class CopyDataMessage
    {
        public const int NormalMessage = 100;
        public const int LogMessage = 101;
        private const int MaxMessageBytes = 4 * 1024 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        [StructLayout(LayoutKind.Sequential)]
        private struct CopyData { public IntPtr Data; public int Length; public IntPtr Buffer; }
        [DllImport("kernel32.dll")] private static extern void SetLastError(uint error);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam, ref CopyData data, uint flags, uint timeout, out IntPtr result);
        public static bool Send(IntPtr hwnd, string message, uint timeout = 3000, int messageType = NormalMessage)
        {
            return SendDetailed(hwnd, message, timeout, messageType).Status == CopyDataSendStatus.Delivered;
        }
        public static CopyDataSendResult SendDetailed(IntPtr hwnd, string message, uint timeout = 3000, int messageType = NormalMessage)
        {
            if (hwnd == IntPtr.Zero || (messageType != NormalMessage && messageType != LogMessage))
                return new CopyDataSendResult { Status = CopyDataSendStatus.Failed, Win32Error = 1400 };
            var bytes = Utf8.GetBytes(message);
            if (bytes.Length == 0 || bytes.Length > MaxMessageBytes)
                return new CopyDataSendResult { Status = CopyDataSendStatus.Rejected };
            var ptr = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
                var data = new CopyData { Data = (IntPtr)messageType, Length = bytes.Length, Buffer = ptr };
                IntPtr result;
                SetLastError(0);
                var sent = SendMessageTimeout(hwnd, 0x004A, IntPtr.Zero, ref data, 3, timeout, out result);
                if (sent == IntPtr.Zero) return new CopyDataSendResult { Status = CopyDataSendStatus.Failed, Win32Error = Marshal.GetLastWin32Error() };
                return new CopyDataSendResult { Status = result == IntPtr.Zero ? CopyDataSendStatus.Rejected : CopyDataSendStatus.Delivered };
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        public static bool TryRead(IntPtr address, out string message)
        {
            int ignored;
            return TryRead(address, out message, out ignored);
        }
        public static bool TryRead(IntPtr address, out string message, out int messageType)
        {
            message = null;
            messageType = 0;
            if (address == IntPtr.Zero) return false;
            try
            {
                var data = (CopyData)Marshal.PtrToStructure(address, typeof(CopyData));
                if ((data.Data != (IntPtr)NormalMessage && data.Data != (IntPtr)LogMessage) || data.Length <= 0 || data.Length > MaxMessageBytes || data.Buffer == IntPtr.Zero) return false;
                var bytes = new byte[data.Length];
                Marshal.Copy(data.Buffer, bytes, 0, bytes.Length);
                message = Utf8.GetString(bytes);
                messageType = data.Data.ToInt32();
                return true;
            }
            catch (Exception) { return false; }
        }
    }
}
