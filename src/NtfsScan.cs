// The volume-reading approach is adapted from folder-size (MIT). See vendor/folder-size/LICENSE.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace DiskDesk {
    internal sealed class NtfsTotals {
        internal sealed class Folder {
            internal string Name;
            internal int Parent;
            internal long Bytes;
        }
        internal readonly List<Folder> Folders=new List<Folder>();
        internal long Files;
        internal int Links, Incomplete;
    }

    internal static class NtfsScan {
        const int Root=5, ChunkSize=4*1024*1024;
        const uint NtfsVolumeData=0x90064;

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool DeviceIoControl(SafeFileHandle handle,uint code,IntPtr input,int inputSize,byte[] output,int size,out int returned,IntPtr overlapped);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetFilePointerEx(SafeFileHandle handle,long offset,IntPtr position,uint method);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool ReadFile(SafeFileHandle handle,IntPtr buffer,int length,out int read,IntPtr overlapped);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern IntPtr VirtualAlloc(IntPtr address,UIntPtr size,uint allocation,uint protection);
        [DllImport("kernel32.dll")] static extern bool VirtualFree(IntPtr address,UIntPtr size,uint release);

        sealed class Chunk {
            internal long Offset;
            internal int First, Length;
        }

        internal static NtfsTotals Read(string root,CancellationToken token,Action<string> progress) {
            token.ThrowIfCancellationRequested();
            string volumePath=Volumes.Id(root);
            if(volumePath==null)throw new IOException("快速扫描需要本机 NTFS 盘符。");
            using(var volume=CreateFile(volumePath.TrimEnd('\\'),0x80000000,3,IntPtr.Zero,3,0,IntPtr.Zero)){
                if(volume.IsInvalid)throw new Win32Exception();
                var data=new byte[96];
                int returned;
                if(!DeviceIoControl(volume,NtfsVolumeData,IntPtr.Zero,0,data,data.Length,out returned,IntPtr.Zero))
                    throw new Win32Exception();
                if(returned<96)throw new InvalidDataException("NTFS 卷信息不完整。");
                int sector=(int)NtfsRecord.U32(data,40), cluster=(int)NtfsRecord.U32(data,44);
                int recordSize=(int)NtfsRecord.U32(data,48);
                long mftLength=NtfsRecord.I64(data,56);
                long start=NtfsRecord.I64(data,64), clusters=NtfsRecord.I64(data,16);
                if(!PowerOfTwo(sector) || sector<512 || sector>65536 || !PowerOfTwo(cluster) || cluster<sector ||
                    !PowerOfTwo(recordSize) || recordSize<512 || recordSize>65536 || start<=0 || start>=clusters ||
                    mftLength<recordSize*16 || mftLength%recordSize!=0 || mftLength/recordSize>8000000)
                    throw new InvalidDataException("NTFS 文件表布局超出支持范围。");

                var aligned=VirtualAlloc(IntPtr.Zero,(UIntPtr)ChunkSize,0x3000,4);
                if(aligned==IntPtr.Zero)throw new Win32Exception();
                var clock=Stopwatch.StartNew();
                try{
                    var first=new byte[Math.Max(sector,recordSize)];
                    ReadAt(volume,aligned,first,checked(start*cluster),first.Length);
                    if(first.Length!=recordSize)Array.Resize(ref first,recordSize);
                    var chunks=Chunks(NtfsRecord.MftRuns(first),cluster,sector,recordSize,clusters,mftLength);
                    var records=new NtfsRecord[mftLength/recordSize];
                    var buffers=new[]{new byte[ChunkSize],new byte[ChunkSize]};
                    Task pending=null;
                    int incomplete=0;
                    var parallel=new ParallelOptions{CancellationToken=token,MaxDegreeOfParallelism=Math.Min(8,Environment.ProcessorCount)};
                    try{
                        ReadAt(volume,aligned,buffers[0],chunks[0].Offset,chunks[0].Length);
                        for(int i=0;i<chunks.Count;i++){
                            token.ThrowIfCancellationRequested();
                            var chunk=chunks[i]; var buffer=buffers[i%2];
                            if(i+1<chunks.Count){
                                var ahead=chunks[i+1];
                                var next=buffers[(i+1)%2];
                                pending=Task.Run(()=>ReadAt(volume,aligned,next,ahead.Offset,ahead.Length));
                            }else pending=null;
                            int count=Math.Min(chunk.Length/recordSize,records.Length-chunk.First);
                            Parallel.For(0,(count+255)/256,parallel,part=>{
                                for(int k=part*256;k<Math.Min((part+1)*256,count);k++){
                                    int at=k*recordSize;
                                    if(!NtfsRecord.Active(buffer,at))continue;
                                    NtfsRecord record;
                                    if(NtfsRecord.Parse(buffer,at,recordSize,out record))records[chunk.First+k]=record;
                                    else Interlocked.Increment(ref incomplete);
                                }
                            });
                            if(pending!=null)pending.GetAwaiter().GetResult();
                            if(progress!=null && clock.ElapsedMilliseconds>=350){
                                progress("NTFS 快速扫描中　已读取文件表 "+(100*(i+1)/chunks.Count)+"%");
                                clock.Restart();
                            }
                        }
                    }finally{
                        if(pending!=null)try{pending.GetAwaiter().GetResult();}catch(IOException){}
                    }
                    return Aggregate(records,incomplete,token);
                }finally{VirtualFree(aligned,UIntPtr.Zero,0x8000);}
            }
        }
        static bool PowerOfTwo(int number){return number>0 && (number&(number-1))==0;}
        static List<Chunk> Chunks(List<NtfsRecord.Run> runs,int cluster,int sector,int size,long volumeClusters,long used){
            var chunks=new List<Chunk>();
            long processed=0;
            foreach(var run in runs){
                if(run.Cluster>=volumeClusters || run.Count>volumeClusters-run.Cluster)break;
                long runLength=checked(cluster*run.Count);
                long bytes=Math.Min(runLength,used-processed);
                if(bytes%size!=0)break;
                for(long offset=0;offset<bytes;offset+=ChunkSize){
                    int length=(int)Math.Min(ChunkSize,bytes-offset);
                    int aligned=(length+sector-1)/sector*sector;
                    if(aligned>runLength-offset)throw new InvalidDataException("NTFS 文件表区段未对齐。");
                    chunks.Add(new Chunk{First=(int)((processed+offset)/size),Offset=checked(run.Cluster*cluster+offset),Length=aligned});
                }
                processed+=bytes;
                if(processed==used)return chunks;
            }
            throw new InvalidDataException("NTFS 文件表区段不完整，将改用普通扫描。");
        }
        static void ReadAt(SafeFileHandle volume,IntPtr aligned,byte[] output,long offset,int length){
            int read;
            if(!SetFilePointerEx(volume,offset,IntPtr.Zero,0) || !ReadFile(volume,aligned,length,out read,IntPtr.Zero))
                throw new IOException("读取 NTFS 文件表失败。",new Win32Exception());
            if(read!=length)throw new IOException("NTFS 文件表读取长度不完整。");
            Marshal.Copy(aligned,output,0,length);
        }

        internal static NtfsTotals Aggregate(NtfsRecord[] records,int incomplete,CancellationToken token){
            if(records.Length<=Root || !records[Root].Directory)throw new InvalidDataException("NTFS 文件表缺少卷根目录。");
            var totals=new NtfsTotals{Incomplete=incomplete};
            for(int i=16;i<records.Length;i++){
                CheckCancellation(token,i);
                var extension=records[i];
                if(extension.Base==0)continue;
                long index=Find(records,extension.Base);
                if(index<16 || records[index].Base!=0)continue;
                Merge(records,(int)index,extension);
            }
            // Build a directory-only tree. The current directory's file names come from the live Win32 listing.
            var children=new int[records.Length];var next=new int[records.Length];
            for(int i=16;i<records.Length;i++){
                CheckCancellation(token,i);
                var record=records[i];
                if(record.Base!=0 || !record.Directory || !ValidName(record.Name.DirectoryName))continue;
                int parent=Find(records,record.Name.Parent);
                if(parent<0 || !records[parent].Directory)continue;
                next[i]=children[parent];children[parent]=i;
            }
            var map=new int[records.Length];
            var ids=new List<int>{Root};
            totals.Folders.Add(new NtfsTotals.Folder{Parent=-1});
            map[Root]=1;
            for(int row=0;row<ids.Count;row++){
                CheckCancellation(token,row);
                for(int child=children[ids[row]];child!=0;child=next[child]){
                    if(records[child].Reparse){totals.Links++;continue;}
                    if(map[child]!=0)continue;
                    map[child]=ids.Count+1;
                    ids.Add(child);
                    totals.Folders.Add(new NtfsTotals.Folder{Parent=row,Name=records[child].Name.DirectoryName});
                }
            }
            for(int i=16;i<records.Length;i++){
                CheckCancellation(token,i);
                var record=records[i];
                if(record.Base!=0 || record.Directory || record.Name.Parent==0)continue;
                AddFile(records,map,totals,record.Name,record);
                if(record.OtherNames!=null)
                    foreach(var name in record.OtherNames)AddFile(records,map,totals,name,record);
            }
            for(int i=totals.Folders.Count-1;i>0;i--){
                CheckCancellation(token,i);
                var folder=totals.Folders[i];
                var parent=totals.Folders[folder.Parent];
                parent.Bytes=checked(parent.Bytes+folder.Bytes);
            }
            return totals;
        }
        static void Merge(NtfsRecord[] records,int index,NtfsRecord extension){
            var record=records[index];
            record.Reparse|=extension.Reparse;
            if(extension.HasData){record.Bytes=extension.Bytes;record.HasData=true;}
            if(extension.Name.Parent!=0)record.AddName(extension.Name);
            if(extension.OtherNames!=null)foreach(var name in extension.OtherNames)record.AddName(name);
            records[index]=record;
        }
        static void AddFile(NtfsRecord[] records,int[] map,NtfsTotals totals,NtfsName name,NtfsRecord record){
            int parent=Find(records,name.Parent);
            if(parent<0 || map[parent]==0)return;
            if(record.Reparse){totals.Links++;return;}
            totals.Files++;
            var folder=totals.Folders[map[parent]-1];
            folder.Bytes=checked(folder.Bytes+record.Bytes);
        }
        static int Find(NtfsRecord[] records,ulong reference){
            ulong id=reference&NtfsRecord.IdMask;
            if(id>=(ulong)records.Length || !records[(int)id].Present || records[(int)id].Sequence!=(ushort)(reference>>48))return -1;
            return (int)id;
        }
        internal static bool ValidName(string name){
            return !String.IsNullOrEmpty(name) && name!="." && name!=".." &&
                name.IndexOf('\\')<0 && name.IndexOf('/')<0 && name.IndexOf(':')<0 && name.IndexOf('\0')<0;
        }
        static void CheckCancellation(CancellationToken token,int index){
            if((index&1023)==0)token.ThrowIfCancellationRequested();
        }
    }
}
