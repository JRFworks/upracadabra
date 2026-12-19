using System.Text.RegularExpressions;
namespace Upracadabra.Core.AppUpdates;
// Recognizes only comments and literal pref calls; it never evaluates JavaScript or retains preference values.
public static class FirefoxCustomSettings
{
    private static readonly Regex Calls = new(@"\G\s*(?:pref|lockPref|defaultPref)\s*\(\s*""(?<key>[A-Za-z0-9_.-]+)""\s*,\s*(?<value>""(?:[^""\\\r\n]|\\[""\\])*""|true|false|-?[0-9]+)\s*\)\s*;", RegexOptions.CultureInvariant);
    public static IReadOnlyDictionary<string,string> Parse(string text)=>Parse(text,null);
    private static IReadOnlyDictionary<string,string> Parse(string text,string? allowedAuthorityKey)
    {
        if (text.Length > 65536) throw new InvalidOperationException("Custom settings exceed budget.");
        // Comments are removed by a scanner so comment markers inside strings stay literal.
        var clean = new System.Text.StringBuilder(); bool quoted = false, escaped = false;
        for (var i=0;i<text.Length;i++)
        {
            var c=text[i];
            if (quoted) { clean.Append(c); if(escaped)escaped=false;else if(c=='\\')escaped=true;else if(c=='"')quoted=false;continue; }
            if(c=='"'){quoted=true;clean.Append(c);continue;}
            if(c=='/'&&i+1<text.Length&&text[i+1]=='/') { while(i<text.Length&&text[i]!='\n')i++;clean.Append('\n');continue; }
            if(c=='/'&&i+1<text.Length&&text[i+1]=='*') { var end=text.IndexOf("*/",i+2,StringComparison.Ordinal);if(end<0)throw new InvalidOperationException("Unclosed comment.");i=end+1;clean.Append(' ');continue; }
            clean.Append(c);
        }
        if(quoted)throw new InvalidOperationException("Unclosed literal.");
        var source=clean.ToString();var position=0;var values=new Dictionary<string,string>(StringComparer.Ordinal);
        while(position<source.Length)
        {
            if(string.IsNullOrWhiteSpace(source[position..]))break;
            var m=Calls.Match(source,position);if(!m.Success||m.Index!=position)throw new InvalidOperationException("Dynamic or unsupported custom settings.");
            var key=m.Groups["key"].Value;
            if(key!=allowedAuthorityKey&&(key.StartsWith("app.update.",StringComparison.OrdinalIgnoreCase)||key.StartsWith("browser.policies.",StringComparison.OrdinalIgnoreCase)
                ||key.Contains("default-browser-agent",StringComparison.OrdinalIgnoreCase)||key.Contains("extensions.",StringComparison.OrdinalIgnoreCase)
                ||Regex.IsMatch(key,"DisableAppUpdate|AppUpdatePin|AppUpdateURL|ManualAppUpdateOnly|BackgroundAppUpdate",RegexOptions.IgnoreCase)))throw new InvalidOperationException("Custom settings affect update authority.");
            if(!values.TryAdd(key,m.Groups["value"].Value))throw new InvalidOperationException("Duplicate custom preference.");position=m.Index+m.Length;
            if(values.Count>128)throw new InvalidOperationException("Custom preference budget exceeded.");
        }
        return values;
    }
    public static string Bootstrap(string text)
    {
        var values=Parse(text);
        if(values.Count!=2||!values.TryGetValue("general.config.obscure_value",out var obscure)||obscure!="0"
            ||!values.TryGetValue("general.config.filename",out var filename)||!Regex.IsMatch(filename,@"\A""[A-Za-z0-9_-]{1,64}\.cfg""\z"))throw new InvalidOperationException("Unsupported AutoConfig bootstrap.");
        return filename[1..^1];
    }
    public static void RequireReleaseChannel(string text)
    {
        var values=Parse(text,"app.update.channel");
        if(values.Count!=1||!values.TryGetValue("app.update.channel",out var release)||release!="\"release\"")throw new InvalidOperationException("Firefox release channel is unproven.");
    }
    public static void RequireReleaseMar(string text)
    {
        if(text.Length>16384)throw new InvalidOperationException("MAR settings exceed budget.");
        var lines=text.Split('\n').Select(x=>x.Trim()).Where(x=>x.Length>0&&!x.StartsWith(';')&&!x.StartsWith('#')).ToArray();
        if(lines.Length!=2||lines[0]!="[Settings]"||lines[1]!="ACCEPTED_MAR_CHANNEL_IDS=firefox-mozilla-release")
            throw new InvalidOperationException("Firefox MAR channel is ambiguous or unsupported.");
    }
    public static void RequireConfiguration(string text)
    {
        var values=Parse(text);
        if(values.Keys.Any(x=>x.StartsWith("general.config.",StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("Nested AutoConfig is unsupported.");
    }
}
