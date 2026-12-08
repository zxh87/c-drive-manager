using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace DiskDesk {
    internal static class NtfsWorker {
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint pid);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint pid);

        internal static bool CanReadVolume {
            get {
                using(var identity=WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        internal static NtfsTotals Read(string root,CancellationToken token,Action<string> progress){
            token.ThrowIfCancellationRequested();
            if(root==null || root!=Volumes.RootOf(root))throw new ArgumentException("需要明确指定单个盘符");
            string nonce=Guid.NewGuid().ToString("N");
            var security=new PipeSecurity();
            using(var identity=WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(identity.User,PipeAccessRights.FullControl,AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),
                PipeAccessRights.FullControl,AccessControlType.Allow));
            using(var pipe=new NamedPipeServerStream(PipeName(nonce),PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,65536,65536,security))
            using(var self=Process.GetCurrentProcess())
            using(var child=Process.Start(new ProcessStartInfo(self.MainModule.FileName,"--ntfs-worker "+nonce+" "+self.Id+" "+root[0]){
                Verb="runas",UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(self.MainModule.FileName)
            })){
                if(child==null)throw new IOException("无法启动 NTFS 快速扫描进程。");
                using(token.Register(pipe.Dispose)){
                    try{
                        var connected=Task.Factory.FromAsync(pipe.BeginWaitForConnection,pipe.EndWaitForConnection,null);
                        var watch=Stopwatch.StartNew();
                        while(!connected.IsCompleted && !child.HasExited && watch.Elapsed.TotalSeconds<15)
                            ((IAsyncResult)connected).AsyncWaitHandle.WaitOne(50);
                        token.ThrowIfCancellationRequested();
                        if(!connected.IsCompleted)throw new IOException("NTFS 快速扫描进程未连接。");
                        connected.GetAwaiter().GetResult();
                        uint pid;
                        if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid) || pid!=child.Id)
                            throw new IOException("NTFS 快速扫描进程的身份不匹配。");
                        using(var reader=new BinaryReader(new BufferedStream(pipe,65536))){
                            int message;
                            while((message=reader.ReadByte())==1){token.ThrowIfCancellationRequested();progress(reader.ReadString());}
                            if(message==2)throw new IOException(reader.ReadString());
                            if(message!=3)throw new InvalidDataException("无法识别 NTFS 扫描结果。");
                            return ReadTotals(reader,token);
                        }
                    }catch(Exception){
                        token.ThrowIfCancellationRequested();
                        throw;
                    }
                }
            }
        }
        static string PipeName(string nonce){return "CDriveManager.Ntfs."+nonce;}

        internal static int Run(string[] args){
            Guid nonce;
            uint parent;
            if(args.Length!=4 || !Guid.TryParseExact(args[1],"N",out nonce) || !UInt32.TryParse(args[2],out parent) ||
                args[3].Length!=1 || args[3][0]<'A' || args[3][0]>'Z' || !CanReadVolume)
                return 2;
            string root=args[3]+@":\";
            try{
                using(var pipe=new NamedPipeClientStream(".",PipeName(nonce.ToString("N")),PipeDirection.InOut,
                    PipeOptions.Asynchronous,TokenImpersonationLevel.Identification))
                using(var cancel=new CancellationTokenSource()){
                    pipe.Connect(4000);
                    uint pid;
                    if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid) || pid!=parent)return 2;
                    Task.Run(()=>{
                        try{pipe.ReadByte();}catch(IOException){}catch(ObjectDisposedException){}
                        try{cancel.Cancel();}catch(ObjectDisposedException){}
                    });
                    using(var writer=new BinaryWriter(new BufferedStream(pipe,65536))){
                        NtfsTotals totals;
                        try{
                            totals=NtfsScan.Read(root,cancel.Token,message=>{
                                writer.Write((byte)1);writer.Write(message);writer.Flush();
                            });
                        }catch(Exception e){
                            if(e is OperationCanceledException)return 1;
                            writer.Write((byte)2);writer.Write(e.GetBaseException().Message);writer.Flush();
                            return 1;
                        }
                        writer.Write((byte)3);
                        WriteTotals(writer,totals,cancel.Token);
                        writer.Flush();
                    }
                }
                return 0;
            }catch(IOException){return 1;}catch(TimeoutException){return 1;}catch(OperationCanceledException){return 1;}
        }
        internal static void WriteTotals(BinaryWriter writer,NtfsTotals totals,CancellationToken token){
            writer.Write(totals.Files);writer.Write(totals.Links);writer.Write(totals.Incomplete);
            writer.Write(totals.Folders.Count);
            foreach(var folder in totals.Folders){
                token.ThrowIfCancellationRequested();
                writer.Write(folder.Parent);writer.Write(folder.Bytes);writer.Write(folder.Name??String.Empty);
            }
        }
        internal static NtfsTotals ReadTotals(BinaryReader reader,CancellationToken token){
            var totals=new NtfsTotals{Files=reader.ReadInt64(),Links=reader.ReadInt32(),Incomplete=reader.ReadInt32()};
            int count=reader.ReadInt32();
            if(count<1 || count>8000000 || totals.Files<0 || totals.Links<0 || totals.Incomplete<0)throw InvalidTotals();
            for(int index=0;index<count;index++){
                token.ThrowIfCancellationRequested();
                var folder=new NtfsTotals.Folder{Parent=reader.ReadInt32(),Bytes=reader.ReadInt64(),Name=reader.ReadString()};
                if(folder.Bytes<0 || (index==0?(folder.Parent!=-1 || folder.Name.Length!=0):
                    (folder.Parent<0 || folder.Parent>=index || folder.Name.Length>255 || !NtfsScan.ValidName(folder.Name))))
                    throw InvalidTotals();
                totals.Folders.Add(folder);
            }
            return totals;
        }
        static InvalidDataException InvalidTotals(){return new InvalidDataException("NTFS 扫描结果不完整或格式无效。");}
    }
}
