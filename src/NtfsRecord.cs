// Adapted from folder-size's FileRecord.cs (MIT). See vendor/folder-size/LICENSE.
using System;
using System.Collections.Generic;
using System.IO;

namespace DiskDesk {
    internal struct NtfsName {
        internal ulong Parent;
        internal string DirectoryName;
    }

    internal struct NtfsRecord {
        internal const ulong IdMask=0x0000FFFFFFFFFFFFUL;
        internal const uint Data=0x80;
        internal ushort Sequence;
        internal ulong Base;
        internal bool Present, Directory, Reparse, HasData;
        internal long Bytes;
        internal NtfsName Name;
        internal List<NtfsName> OtherNames;

        internal static ushort U16(byte[] data,int at){return BitConverter.ToUInt16(data,at);}
        internal static uint U32(byte[] data,int at){return BitConverter.ToUInt32(data,at);}
        internal static long I64(byte[] data,int at){return BitConverter.ToInt64(data,at);}
        static ulong Reference(byte[] data,int at){return BitConverter.ToUInt64(data,at);}

        internal static bool Active(byte[] data,int at) {
            return U32(data,at)==0x454C4946 && (U16(data,at+22)&1)!=0;
        }
        internal static bool Fixup(byte[] data,int at,int length) {
            int usa=U16(data,at+4), count=U16(data,at+6);
            if(count<2 || usa<8 || usa+count*2>length || length%(count-1)!=0)return false;
            int stride=length/(count-1);
            if(stride<512 || (stride&(stride-1))!=0)return false;
            ushort marker=U16(data,at+usa);
            for(int i=1;i<count;i++){
                int end=at+i*stride-2;
                if(U16(data,end)!=marker)return false;
                data[end]=data[at+usa+i*2];data[end+1]=data[at+usa+i*2+1];
            }
            return true;
        }
        internal static bool Bounds(byte[] data,int at,int length,out int first,out int end) {
            long used=U32(data,at+24);
            first=at+U16(data,at+20);end=at+(int)Math.Min(used,length);
            return first>=at+42 && first<=end-4 && used<=length;
        }

        internal static bool Parse(byte[] data,int at,int length,out NtfsRecord record) {
            record=new NtfsRecord();
            if(!Fixup(data,at,length))return false;
            int start,end;
            if(!Bounds(data,at,length,out start,out end))return false;
            record.Sequence=U16(data,at+16);
            record.Base=Reference(data,at+32);
            record.Directory=(U16(data,at+22)&2)!=0;
            for(int position=start;position<=end-4;){
                uint type=U32(data,position);
                if(type==UInt32.MaxValue){record.Present=true;return true;}
                if(position>end-16)return false;
                uint size=U32(data,position+4);
                bool resident=data[position+8]==0;
                if(size<(resident?24:64) || size>end-position)return false;
                bool unnamed=data[position+9]==0;
                if(type==0xC0)record.Reparse=true;
                if(resident){
                    int offset=U16(data,position+20);
                    uint valueLength=U32(data,position+16);
                    if(offset<24 || offset>size || valueLength>size-offset)return false;
                    int value=position+offset;
                    if(type==0x10 && valueLength>=36)record.Reparse|=(U32(data,value+32)&0x400)!=0;
                    if(type==0x30 && valueLength>=66){
                        int nameLength=data[value+64];
                        byte space=data[value+65];
                        if(nameLength*2+66>valueLength || nameLength==0 || space>3)return false;
                        // DOS aliases describe names already present in a long-name attribute.
                        if(space!=2){
                            var name=new NtfsName{Parent=Reference(data,value)};
                            if(record.Directory || record.Base!=0)name.DirectoryName=System.Text.Encoding.Unicode.GetString(data,value+66,nameLength*2);
                            record.AddName(name);
                        }
                    }
                    if(type==Data && unnamed){record.Bytes=valueLength;record.HasData=true;}
                }else if(type==Data && unnamed && I64(data,position+16)==0){
                    record.Bytes=I64(data,position+48);record.HasData=true;
                    if(record.Bytes<0)return false;
                }
                position+=(int)size;
            }
            return false;
        }
        internal void AddName(NtfsName name) {
            if(Name.Parent==0){Name=name;return;}
            if(OtherNames==null)OtherNames=new List<NtfsName>();
            OtherNames.Add(name);
        }

        internal sealed class Run {
            internal long Cluster, Count;
        }
        internal static List<Run> MftRuns(byte[] record) {
            int first,end;
            if(!Active(record,0) || !Fixup(record,0,record.Length) || !Bounds(record,0,record.Length,out first,out end))
                throw new InvalidDataException("无法解析 NTFS 文件表的首条记录。");
            for(int at=first;at<=end-16;){
                uint type=U32(record,at), size=U32(record,at+4);
                if(type==UInt32.MaxValue || size<16 || size>end-at)break;
                if(type==Data && size>=64 && record[at+8]==1 && record[at+9]==0 && I64(record,at+16)==0){
                    int relative=U16(record,at+32);
                    if(relative>=64 && relative<size)return DecodeRuns(record,at+relative,at+(int)size);
                }
                at+=(int)size;
            }
            throw new InvalidDataException("NTFS 文件表缺少有效的数据区段。");
        }
        static List<Run> DecodeRuns(byte[] data,int at,int end) {
            var runs=new List<Run>();
            long cluster=0;
            while(at<end){
                int header=data[at++];
                if(header==0 && runs.Count>0)return runs;
                int lengthBytes=header&15, offsetBytes=header>>4;
                if(lengthBytes==0 || lengthBytes>8 || offsetBytes==0 || offsetBytes>8 || at>end-lengthBytes-offsetBytes)break;
                long length=Number(data,at,lengthBytes,false);
                cluster=checked(cluster+Number(data,at+lengthBytes,offsetBytes,true));
                if(length<=0 || cluster<0)break;
                runs.Add(new Run{Cluster=cluster,Count=length});
                at+=lengthBytes+offsetBytes;
            }
            throw new InvalidDataException("NTFS 文件表区段超出支持范围。");
        }
        static long Number(byte[] data,int at,int length,bool signed) {
            long number=0;
            for(int i=0;i<length;i++)number|=(long)data[at+i]<<(8*i);
            if(signed && length<8 && (data[at+length-1]&128)!=0)number|=-1L<<(8*length);
            return number;
        }
    }
}
