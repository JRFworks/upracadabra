using System.Runtime.InteropServices;
using System.Text;
using Upracadabra.Core.AppUpdates;
namespace Upracadabra.Platform.Windows.AppUpdates;
// Read-only MSI registration/cache metadata. Never invokes install/configuration/repair.
public static class MsiUpgradeIdentityReader
{
 public static MsiUpgradeIdentity? Read(string? productCode,string? scope)
 {
  if(!Guid.TryParse(productCode,out var parsed)||scope is not ("machine" or "user"))return null;
  var code=parsed.ToString("B").ToUpperInvariant();var found=new List<MsiUpgradeIdentity>();
  foreach(var context in Contexts(scope))
  {
   var cache=Info(code,context,"LocalPackage");if(cache is null||!Path.IsPathFullyQualified(cache)||cache.StartsWith(@"\\",StringComparison.Ordinal))continue;
   uint database=0,summary=0;
   try
   {
    if(MsiOpenDatabase(cache,IntPtr.Zero,out database)!=0)continue;
    string? Property(string field)
    {
     uint view=0,record=0;var q=(char)96;
     try{if(MsiDatabaseOpenView(database,$"SELECT {q}Value{q} FROM {q}Property{q} WHERE {q}Property{q} = '{field}'",out view)!=0||MsiViewExecute(view,0)!=0||MsiViewFetch(view,out record)!=0)return null;var value=new StringBuilder(2048);uint size=(uint)value.Capacity;return MsiRecordGetString(record,1,value,ref size)==0?value.ToString():null;}
     finally{if(record!=0)MsiCloseHandle(record);if(view!=0)MsiCloseHandle(view);}
    }
    if(!string.Equals(Property("ProductCode"),code,StringComparison.OrdinalIgnoreCase)||!Guid.TryParse(Property("UpgradeCode"),out var family))continue;
    if(MsiGetSummaryInformation(database,null,0,out summary)!=0)continue;
    var template=new StringBuilder(2048);uint length=(uint)template.Capacity;
    if(MsiSummaryInfoGetProperty(summary,7,out _,out _,out _,template,ref length)!=0||AppUpdateGuards.ParseMsiArchitecture(template.ToString()) is not {} architecture)continue;
    var name=Property("ProductName");var publisher=Property("Manufacturer");var version=Property("ProductVersion");
    if(string.IsNullOrWhiteSpace(name)||string.IsNullOrWhiteSpace(publisher)||string.IsNullOrWhiteSpace(version))continue;
    found.Add(new(code,family.ToString("B").ToUpperInvariant(),name,publisher,version,architecture,scope));
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentException){return null;}
   finally{if(summary!=0)MsiCloseHandle(summary);if(database!=0)MsiCloseHandle(database);}
  }
  return found.Count==1?found[0]:null;
 }
 public static bool RegistrationPresentOrUnknown(string code,string scope)
 {
  if(!Guid.TryParse(code,out _)||scope is not ("user" or "machine"))return true;
  foreach(var context in Contexts(scope)){var text=new StringBuilder(2048);uint length=(uint)text.Capacity;if(MsiGetProductInfoEx(code,null,context,"InstalledProductName",text,ref length)!=1605)return true;}
  return false;
 }
 public static int RelatedInstalledCount(string upgradeCode)
 {
  if(!Guid.TryParse(upgradeCode,out _))return -1;var count=0;
  for(uint index=0;index<64;index++){var code=new StringBuilder(39);var status=MsiEnumRelatedProducts(upgradeCode,0,index,code);if(status==259)return count;if(status!=0)return -1;count++;}
  return -1;
 }
 private static uint[] Contexts(string scope)=>scope=="machine"?[4]:scope=="user"?[1,2]:[];
 private static string? Info(string code,uint context,string field){var text=new StringBuilder(32768);uint length=(uint)text.Capacity;return MsiGetProductInfoEx(code,null,context,field,text,ref length)==0?text.ToString():null;}
 [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiGetProductInfoExW")]private static extern uint MsiGetProductInfoEx(string code,string? sid,uint context,string property,StringBuilder value,ref uint size);
 [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiEnumRelatedProductsW")]private static extern uint MsiEnumRelatedProducts(string code,uint reserved,uint index,StringBuilder product);
 [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiOpenDatabaseW")]private static extern uint MsiOpenDatabase(string path,IntPtr persist,out uint database);
 [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiDatabaseOpenViewW")]private static extern uint MsiDatabaseOpenView(uint database,string query,out uint view);
 [DllImport("msi.dll")]private static extern uint MsiViewExecute(uint view,uint record);
 [DllImport("msi.dll")]private static extern uint MsiViewFetch(uint view,out uint record);
 [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiRecordGetStringW")]private static extern uint MsiRecordGetString(uint record,uint field,StringBuilder value,ref uint size);
 [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiGetSummaryInformationW")]private static extern uint MsiGetSummaryInformation(uint database,string? path,uint count,out uint summary);
 [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiSummaryInfoGetPropertyW")]private static extern uint MsiSummaryInfoGetProperty(uint summary,uint property,out uint type,out int integer,out System.Runtime.InteropServices.ComTypes.FILETIME time,StringBuilder value,ref uint size);
 [DllImport("msi.dll")]private static extern uint MsiCloseHandle(uint handle);
}
