using System;
using System.IO;
using System.Runtime.InteropServices;

namespace DiskDesk {
    // Shell file operation. Abort if the shell switches to permanent deletion.
    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation {
        void Advise(IntPtr sink,out uint cookie); void Unadvise(uint cookie);
        void SetOperationFlags(uint flags); void SetProgressMessage(IntPtr s); void SetProgressDialog(IntPtr d);
        void SetProperties(IntPtr p); void SetOwnerWindow(IntPtr hwnd); void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items); void RenameItem(IntPtr item,IntPtr name,IntPtr sink);
        void RenameItems(IntPtr items,IntPtr name); void MoveItem(IntPtr item,IntPtr dest,IntPtr name,IntPtr sink);
        void MoveItems(IntPtr items,IntPtr dest); void CopyItem(IntPtr item,IntPtr dest,IntPtr name,IntPtr sink);
        void CopyItems(IntPtr items,IntPtr dest); void DeleteItem(IntPtr item,ISink sink);
        void DeleteItems(IntPtr items); void NewItem(IntPtr dest,uint attr,IntPtr name,IntPtr template,IntPtr sink);
        void PerformOperations(); void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)]out bool aborted);
    }
    [Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown),ComVisible(true)]
    public interface ISink {
        void StartOperations(); void FinishOperations(int hr);
        void PreRenameItem(uint f,IntPtr item,IntPtr name); void PostRenameItem(uint f,IntPtr i,IntPtr n,int hr,IntPtr result);
        void PreMoveItem(uint f,IntPtr i,IntPtr d,IntPtr n); void PostMoveItem(uint f,IntPtr i,IntPtr d,IntPtr n,int hr,IntPtr r);
        void PreCopyItem(uint f,IntPtr i,IntPtr d,IntPtr n); void PostCopyItem(uint f,IntPtr i,IntPtr d,IntPtr n,int hr,IntPtr r);
        [PreserveSig] int PreDeleteItem(uint flags,IntPtr item); void PostDeleteItem(uint flags,IntPtr item,int hr,IntPtr recycled);
        void PreNewItem(uint f,IntPtr d,IntPtr n); void PostNewItem(uint f,IntPtr d,IntPtr n,IntPtr t,uint attr,int hr,IntPtr r);
        void UpdateProgress(uint total,uint done); void ResetTimer(); void PauseTimer(); void ResumeTimer();
    }
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    public sealed class RecycleReceipt : ISink {
        public bool Recycled;
        public int Error;
        public int PreDeleteItem(uint flags,IntPtr item) { return (flags & 0x80)!=0 ? 0 : unchecked((int)0x80004004); }
        public void PostDeleteItem(uint flags,IntPtr item,int hr,IntPtr recycled) { Error=hr; Recycled=hr>=0 && recycled!=IntPtr.Zero; }
        public void StartOperations(){} public void FinishOperations(int hr){}
        public void PreRenameItem(uint f,IntPtr i,IntPtr n){} public void PostRenameItem(uint f,IntPtr i,IntPtr n,int hr,IntPtr r){}
        public void PreMoveItem(uint f,IntPtr i,IntPtr d,IntPtr n){} public void PostMoveItem(uint f,IntPtr i,IntPtr d,IntPtr n,int hr,IntPtr r){}
        public void PreCopyItem(uint f,IntPtr i,IntPtr d,IntPtr n){} public void PostCopyItem(uint f,IntPtr i,IntPtr d,IntPtr n,int hr,IntPtr r){}
        public void PreNewItem(uint f,IntPtr d,IntPtr n){} public void PostNewItem(uint f,IntPtr d,IntPtr n,IntPtr t,uint attr,int hr,IntPtr r){}
        public void UpdateProgress(uint total,uint done){} public void ResetTimer(){} public void PauseTimer(){} public void ResumeTimer(){}
    }
    static class RecycleShell {
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
        static extern void SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,out IntPtr item);
        public static void Send(string path) {
            var iid=new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
            var op=(IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09")));
            IntPtr item=IntPtr.Zero;
            try {
                SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out item);
                var receipt=new RecycleReceipt();
                // RECYCLEONDELETE, EARLYFAILURE, NOERRORUI, NOCONFIRMATION and SILENT.
                op.SetOperationFlags(0x80000 | 0x100000 | 0x400 | 0x10 | 4);
                op.DeleteItem(item,receipt); op.PerformOperations();
                bool aborted; op.GetAnyOperationsAborted(out aborted);
                Marshal.ThrowExceptionForHR(receipt.Error);
                if(aborted || !receipt.Recycled) throw new IOException("Windows 未确认此项目已进入回收站");
            } finally { if(item!=IntPtr.Zero) Marshal.Release(item); Marshal.FinalReleaseComObject(op); }
        }
    }
}
