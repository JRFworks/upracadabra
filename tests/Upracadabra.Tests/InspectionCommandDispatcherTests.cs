using Upracadabra.App;
using Xunit;
namespace Upracadabra.Tests;
public sealed class InspectionCommandDispatcherTests
{
    public static TheoryData<string[]> Malformed => new()
    {
        new[]{"--inspect-firefox-vendor-admission"},
        new[]{"--inspect-firefox-vendor-admission",@"C:\fixture", "extra"},
        new[]{"--inspect-legacy-fingerprint"},
        new[]{"--inspect-legacy-fingerprint",@"C:\fixture.json"},
        new[]{"--inspect-legacy-fingerprint",@"C:\fixture.json",@"C:\output","extra"},
        new[]{"--inspect-firefox-vendor-admission",""},
        new[]{"--inspect-firefox-vendor-admission","   "},
        new[]{"--inspect-firefox-vendor-admission","relative"},
        new[]{"--inspect-firefox-vendor-admission", "\0"},
        new[]{"--inspect-firefox-vendor-admission",@"C:\bad?.json"},
        new[]{"--inspect-legacy-fingerprint",@"C:\input.json", ""},
        new[]{"--inspect-legacy-fingerprint","--unexpected",@"C:\output"}
    };
    [Theory][MemberData(nameof(Malformed))]
    public void Malformed_inspection_never_enters_diagnostics_or_production_factories(string[] args)
    {
        var production=0;var backend=0;var journal=0;var inventory=0;var inspection=0;var exit=0;
        var error=Record.Exception(()=>exit=InspectionCommandDispatcher.Run(args,_=>inspection++,(a,b)=>inspection++,()=>{production++;backend++;journal++;inventory++;return 0;}));
        Assert.Null(error);Assert.Equal(42,exit);Assert.Equal(0,inspection);
        Assert.Equal(0,production);Assert.Equal(0,backend);Assert.Equal(0,journal);Assert.Equal(0,inventory);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public void Valid_inspection_dispatches_only_its_bound_handler(bool legacy)
    {
        var calls=new List<string>();var args=legacy?new[]{"--inspect-legacy-fingerprint",@"C:\input.json",@"C:\output"}:new[]{"--inspect-firefox-vendor-admission",@"C:\output"};
        Assert.Equal(0,InspectionCommandDispatcher.Run(args,path=>calls.Add(path),(input,path)=>calls.Add(input+"|"+path),()=>throw new InvalidOperationException("Production must be absent")));
        Assert.Equal(legacy?@"C:\input.json|C:\output":@"C:\output",Assert.Single(calls));
    }
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Retired_outcome_mode_never_enters_any_startup_or_diagnostic(int extraArguments)
    {
        var args = new[] { "--owner-outcome-test" }.Concat(Enumerable.Repeat("unused", extraArguments)).ToArray();
        var result = InspectionCommandDispatcher.Run(args,
            _ => throw new InvalidOperationException("Retired mode reached inspection"),
            (_, _) => throw new InvalidOperationException("Retired mode reached legacy inspection"),
            () => 99);
        Assert.Equal(42, result);
    }
    [Fact]public void Ordinary_entry_preserves_startup_exit()
    {var calls=0;Assert.Equal(7,InspectionCommandDispatcher.Run([],p=>throw new Exception(),(a,b)=>throw new Exception(),()=>{calls++;return 7;}));Assert.Equal(1,calls);}
}
