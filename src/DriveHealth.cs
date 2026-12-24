using System;
using System.Collections.Generic;
using System.Management;
using System.Threading.Tasks;

namespace TabExplorer
{
    // Read Windows' disk status, not a score inferred from free space.
    internal sealed class DriveHealth
    {
        internal string State="不明", Detail="";
        internal bool Alert;
        internal int DiskNumber=-1;
        internal static DriveHealth FromCode(int code)
        {
            return new DriveHealth { State=code==0?"正常":code==1?"注意":code==2?"異常":"不明", Alert=code==1 || code==2 };
        }
        static readonly object gate=new object();
        static Task<Dictionary<string,DriveHealth>> pending;
        static int generation, reading;
        static readonly System.Diagnostics.Stopwatch age=new System.Diagnostics.Stopwatch();
        internal static void InvalidateDevices(){lock(gate) generation++;}
        internal static async Task<Dictionary<string,DriveHealth>> Read(bool refresh=false)
        {
            Task<Dictionary<string,DriveHealth>> work;
            int token;
            lock(gate) token=generation;
            Task deadline=null;
            while(deadline==null || !deadline.IsCompleted)
            {
                bool current;
                lock(gate)
                {
                    if(generation!=token)return null;
                    // One in-memory snapshot for all letters. No background timer or disk writes.
                    if(reading==token && pending!=null && pending.Status==TaskStatus.RanToCompletion &&
                        age.IsRunning && age.ElapsedMilliseconds<(refresh?5000:120000))
                        return pending.Result;
                    if(pending==null || pending.IsCompleted)
                    {
                        reading=token;
                        pending=Task.Run(()=>{
                            var snapshot=Query();
                            lock(gate)age.Restart();
                            return snapshot;
                        });
                    }
                    work=pending;
                    current=reading==token;
                }
                if(deadline==null)deadline=Task.Delay(8000);
                if(await Task.WhenAny(work,deadline).ConfigureAwait(false)!=work)return null;
                // A previous device set was still being queried. Never publish its
                // result for a reused drive letter or start a parallel WMI query.
                if(!current)continue;
                lock(gate) return generation==token && work.Status==TaskStatus.RanToCompletion ? work.Result:null;
            }
            return null;
        }
        const string Scope=@"root\Microsoft\Windows\Storage";
        static void Each(string query,Action<ManagementObject> action)
        {
            using(var search=new ManagementObjectSearcher(Scope,query))
            {
                search.Options.Timeout=TimeSpan.FromSeconds(3);
                using(var results=search.Get())
                    foreach(ManagementObject item in results)using(item)action(item);
            }
        }
        static Dictionary<string,DriveHealth> Query()
        {
            var result=new Dictionary<string,DriveHealth>(StringComparer.OrdinalIgnoreCase);
            var numbers=new Dictionary<string,int>();
            try
            {
                Each("SELECT DriveLetter,DiskNumber FROM MSFT_Partition",part=>{
                    if(part["DriveLetter"]==null || part["DiskNumber"]==null)return;
                    char letter=Char.ToUpperInvariant(Convert.ToChar(part["DriveLetter"]));
                    if(letter<'A'||letter>'Z')return;
                    string root=letter+@":\";
                    numbers[root]=numbers.ContainsKey(root)?-1:Convert.ToInt32(part["DiskNumber"]);
                });
                Each("SELECT * FROM MSFT_Disk",disk=>{
                    if(disk["Number"]==null || disk["HealthStatus"]==null)return;
                    int number=Convert.ToInt32(disk["Number"]);
                    if(!numbers.ContainsValue(number))return;
                    var health=FromCode(Convert.ToInt32(disk["HealthStatus"]));
                    health.DiskNumber=number;
                    foreach(var pair in numbers)if(pair.Value==number)result[pair.Key]=health;
                    // Optional counters may require elevated access. Never request it.
                    try
                    {
                        Each("ASSOCIATORS OF {"+disk.Path.RelativePath+"} WHERE AssocClass=MSFT_DiskToStorageReliabilityCounter ResultClass=MSFT_StorageReliabilityCounter",info=>{
                            int temp=Convert.ToInt32(info["Temperature"]),hours=Convert.ToInt32(info["PowerOnHours"]);
                            if(temp>0 && temp<255)health.Detail+="　"+temp+"℃";
                            if(hours>0 && hours<65535)health.Detail+="　通電 "+hours.ToString("N0")+" 時間";
                        });
                    }
                    catch(ManagementException){}
                    catch(UnauthorizedAccessException){}
                    catch(System.Runtime.InteropServices.COMException){}
                });
            }
            catch(Exception){ /* Unsupported provider, missing permissions or device removal. */ }
            return result;
        }
    }
}
