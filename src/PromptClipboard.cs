using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace DiskDesk {
    internal static class PromptClipboard {
        [DllImport("user32.dll", SetLastError=true)] static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("user32.dll", SetLastError=true)] static extern bool EmptyClipboard();
        [DllImport("user32.dll", SetLastError=true)] static extern IntPtr SetClipboardData(uint format, IntPtr data);
        [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
        [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr GlobalLock(IntPtr block);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr block);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr block);

        public static async Task Copy(IntPtr window, string text) {
            byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
            IntPtr block = GlobalAlloc(2, (UIntPtr)bytes.Length); // GMEM_MOVEABLE
            if (block == IntPtr.Zero) throw new Win32Exception();
            try {
                IntPtr memory = GlobalLock(block);
                if (memory == IntPtr.Zero) throw new Win32Exception();
                try { Marshal.Copy(bytes,0,memory,bytes.Length); }
                finally { GlobalUnlock(block); }

                for (int attempt = 0; !OpenClipboard(window); attempt++) {
                    if (attempt >= 15) throw new Win32Exception();
                    await Task.Delay(65);
                }
                try {
                    if (!EmptyClipboard() || SetClipboardData(13,block) == IntPtr.Zero) throw new Win32Exception();
                    block = IntPtr.Zero; // The system now owns the Unicode text.
                } finally { CloseClipboard(); }
            } finally { if (block != IntPtr.Zero) GlobalFree(block); }
        }
    }
}
