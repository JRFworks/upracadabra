using System.Runtime.InteropServices;
using System.Text.Json;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class FirefoxVendorStorageTests
{
    [Fact]public void LegacyFixedAppInstallerShapeKeepsItsPreExtensionFingerprint()
    {
        var json=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","legacy-appinstaller-sanitized.json"));
        var app=JsonSerializer.Deserialize<InstalledApp>(json)!;
        Assert.Null(app.FirefoxInstallation);Assert.Equal("007CF1568B0538E9CC07D5F3B693BA8373CA0AA98A0A3527B501BDCBD263D531",UpdatePlanningRequest.Fingerprint(app));
    }
    [Fact]public void HeldVendorFileBlocksWritesAndRenamesAndAncestryRename()
    {
        var root=Path.Combine(Path.GetTempPath(),"Upracadabra-firefox-staging-inert-"+Guid.NewGuid().ToString("N"));
        using var lease=JournalFileAccess.AcquireRoot(root,true);string identity;
        using(var output=JournalFileAccess.OpenVendorFile(lease,"installer.exe",true)){output.Write("inert bytes"u8);output.Flush(true);identity=JournalFileAccess.Identity(output.SafeFileHandle);}
        using var input=JournalFileAccess.OpenVendorFile(lease,"installer.exe");Assert.Equal(identity,JournalFileAccess.Identity(input.SafeFileHandle));
        Assert.Throws<IOException>(()=>File.Open(Path.Combine(root,"installer.exe"),FileMode.Open,FileAccess.Write,FileShare.ReadWrite));
        Assert.Throws<IOException>(()=>File.Move(Path.Combine(root,"installer.exe"),Path.Combine(root,"renamed.exe")));
        Assert.Throws<IOException>(()=>Directory.Move(root,root+"-renamed"));
        Assert.Throws<IOException>(()=>JournalFileAccess.OpenVendorFile(lease,"..\\outside.exe",true));
    }
    [Fact]public void VendorReadRejectsHardLinkedFile()
    {
        var root=Path.Combine(Path.GetTempPath(),"Upracadabra-firefox-hardlink-inert-"+Guid.NewGuid().ToString("N"));
        using(var created=JournalFileAccess.AcquireRoot(root,true)){using var output=JournalFileAccess.OpenVendorFile(created,"installer.exe",true);output.Write("inert"u8);}
        Assert.True(CreateHardLink(Path.Combine(root,"alias.exe"),Path.Combine(root,"installer.exe"),IntPtr.Zero));
        using var lease=JournalFileAccess.AcquireRoot(root,false);
        Assert.Throws<IOException>(()=>JournalFileAccess.OpenVendorFile(lease,"installer.exe"));
    }
    [Theory][InlineData("corrupt")][InlineData("nonempty")][InlineData("unknown-schema")]
    public void PinProofRejectsUnknownOrNonemptySnapshot(string fault)
    {
        if(fault=="corrupt"){Assert.Throws<IOException>(()=>FirefoxPinEvidence.RequireEmptyKnownSchema(new byte[1024]));return;}
        var schema="CREATE TABLE metadata(name TEXT PRIMARY KEY NOT NULL,value TEXT NOT NULL);INSERT INTO metadata VALUES('majorVersion','1'),('minorVersion','0');CREATE TABLE pin(package_id TEXT NOT NULL,source_id TEXT NOT NULL,type INT64 NOT NULL,version TEXT NOT NULL);";
        var bytes=Database(schema+(fault=="nonempty"?"INSERT INTO pin VALUES('Mozilla.Firefox','winget',1,'');":"CREATE TABLE other(value TEXT);"));
        Assert.Throws<IOException>(()=>FirefoxPinEvidence.RequireEmptyKnownSchema(bytes));
    }
    [Fact]public void EmptyKnownPinSchemaIsReadOnlyAndAdmissible()
    {var bytes=Database("CREATE TABLE metadata(name TEXT PRIMARY KEY NOT NULL,value TEXT NOT NULL);INSERT INTO metadata VALUES('majorVersion','1'),('minorVersion','0');CREATE TABLE pin(package_id TEXT NOT NULL,source_id TEXT NOT NULL,type INT64 NOT NULL,version TEXT NOT NULL);");var original=bytes.ToArray();FirefoxPinEvidence.RequireEmptyKnownSchema(bytes);Assert.Equal(original,bytes);}
    private static (string Parent,string Name,string DirectoryId,string FileId) Stage()
    {
        var parent=Path.Combine(Path.GetTempPath(),"Upracadabra-firefox-cleanup-inert-"+Guid.NewGuid().ToString("N"));
        return StageIn(parent);
    }
    private static (string Parent,string Name,string DirectoryId,string FileId) StageIn(string parent)
    {
        var name=Guid.NewGuid().ToString("N");using var lease=JournalFileAccess.AcquireRoot(Path.Combine(parent,name),true);
        using var file=JournalFileAccess.OpenVendorFile(lease,"installer.exe",true);file.Write("inert only"u8);
        return(parent,name,JournalFileAccess.DirectoryIdentity(lease),JournalFileAccess.Identity(file.SafeFileHandle));
    }
    [Fact]public void VerifiedStageReleaseSupportsMoreThanFourUpdatesWithoutSweepingOtherStages()
    {
        var unknown=Stage();var unknownPath=Path.Combine(unknown.Parent,unknown.Name);
        for(var i=0;i<6;i++)
        {
            var stage=StageIn(unknown.Parent);
            Assert.True(JournalFileAccess.ReleaseVendorStage(stage.Parent,stage.Name,stage.DirectoryId,stage.FileId,true));
            Assert.False(Directory.Exists(Path.Combine(stage.Parent,stage.Name)));
            Assert.True(File.Exists(Path.Combine(unknownPath,"installer.exe")));
        }
    }
    [Theory][InlineData("unknown-completion")][InlineData("unverified")][InlineData("directory-identity")][InlineData("file-identity")][InlineData("extra-entry")]
    public void StageReleaseRefusesUncertainOrChangedStage(string fault)
    {
        var stage=Stage();var path=Path.Combine(stage.Parent,stage.Name);
        if(fault=="extra-entry")File.WriteAllText(Path.Combine(path,"unowned.txt"),"retain me");
        Assert.False(JournalFileAccess.ReleaseVendorStage(stage.Parent,stage.Name,fault=="directory-identity"?"wrong":stage.DirectoryId,fault=="file-identity"?"wrong":stage.FileId,fault is not ("unknown-completion" or "unverified")));
        Assert.True(File.Exists(Path.Combine(path,"installer.exe")));
        if(fault=="extra-entry")Assert.True(File.Exists(Path.Combine(path,"unowned.txt")));
    }
    [Fact]public void StageReleaseLockFailurePreservesExactFilesAndReturnsWithoutThrowing()
    {
        var stage=Stage();var path=Path.Combine(stage.Parent,stage.Name);
        using var held=JournalFileAccess.AcquireRoot(path,false);
        Assert.False(JournalFileAccess.ReleaseVendorStage(stage.Parent,stage.Name,stage.DirectoryId,stage.FileId,true));
        Assert.Equal("inert only",File.ReadAllText(Path.Combine(path,"installer.exe")));
    }
    [Fact]public void ProvenNoMutationCanReleaseAnEmptyExactStage()
    {
        var parent=Path.Combine(Path.GetTempPath(),"Upracadabra-firefox-empty-inert-"+Guid.NewGuid().ToString("N"));var name=Guid.NewGuid().ToString("N");string id;
        using(var lease=JournalFileAccess.AcquireRoot(Path.Combine(parent,name),true))id=JournalFileAccess.DirectoryIdentity(lease);
        Assert.True(JournalFileAccess.ReleaseVendorStage(parent,name,id,null,true));Assert.False(Directory.Exists(Path.Combine(parent,name)));
    }
    private static byte[] Database(string sql)
    {
        Assert.Equal(0,sqlite3_open(":memory:",out var db));IntPtr data=IntPtr.Zero;
        try{Assert.Equal(0,sqlite3_exec(db,sql,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero));data=sqlite3_serialize(db,"main",out var length,0);Assert.InRange(length,1,65536);var bytes=new byte[(int)length];Marshal.Copy(data,bytes,0,bytes.Length);return bytes;}
        finally{if(data!=IntPtr.Zero)sqlite3_free(data);sqlite3_close(db);}
    }
    [DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool CreateHardLink(string link,string target,IntPtr security);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern int sqlite3_open([MarshalAs(UnmanagedType.LPUTF8Str)]string name,out IntPtr db);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern int sqlite3_exec(IntPtr db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,IntPtr callback,IntPtr arg,IntPtr error);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern IntPtr sqlite3_serialize(IntPtr db,[MarshalAs(UnmanagedType.LPUTF8Str)]string name,out long length,uint flags);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern void sqlite3_free(IntPtr value);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]private static extern int sqlite3_close(IntPtr db);
}
