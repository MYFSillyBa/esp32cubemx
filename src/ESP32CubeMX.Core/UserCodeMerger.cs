using System.Text.RegularExpressions;

namespace ESP32CubeMX.Core;

public sealed class UserCodeMerger
{
    private sealed record Block(string Name,int Start,int End,string Body);
    private static readonly Regex Marker=new(@"^[ \t]*/\*[ \t]*USER CODE (BEGIN|END) ([A-Za-z0-9_]+)(?:[ \t]+/[^\r\n]*)?[ \t]*\*/[ \t]*(?:\r?\n|$)",RegexOptions.Multiline);
    private static readonly Regex MarkerPrefix=new(@"^[ \t]*/\*[ \t]*USER CODE (?:BEGIN|END)\b",RegexOptions.Multiline);
    private readonly string contents;
    private readonly List<Block> blocks=[];

    public UserCodeMerger(string contents)
    {
        this.contents=contents;
        MatchCollection matches=Marker.Matches(contents);
        if(matches.Count!=MarkerPrefix.Matches(contents).Count)throw new IOException("USER CODE 标记格式无效。");
        Match? begin=null;
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(Match match in matches)
        {
            string name=match.Groups[2].Value;
            if(match.Groups[1].Value=="BEGIN")
            {
                if(begin is not null||!names.Add(name))throw new IOException($"USER CODE 区块重复或嵌套：{name}。");
                begin=match;
            }
            else
            {
                if(begin is null||begin.Groups[2].Value!=name)throw new IOException($"USER CODE 区块不匹配：{name}。");
                int start=begin.Index+begin.Length;
                blocks.Add(new(name,start,match.Index,contents[start..match.Index]));
                begin=null;
            }
        }
        if(begin is not null)throw new IOException($"USER CODE 区块缺少结束标记：{begin.Groups[2].Value}。");
    }

    public bool HasBlocks=>blocks.Count>0;
    public bool HasContent=>blocks.Any(b=>!string.IsNullOrWhiteSpace(b.Body));
    public string Skeleton=>Replace(_=>"");
    public IReadOnlyDictionary<string,string> Sections=>blocks.ToDictionary(b=>b.Name,b=>b.Body,StringComparer.Ordinal);
    public string TransformUserCode(Func<string,string> transform)=>Replace(b=>transform(b.Body));

    public string Merge(UserCodeMerger previous)
    {
        foreach(var old in previous.blocks.Where(b=>!string.IsNullOrWhiteSpace(b.Body)))
            if(!blocks.Any(b=>b.Name==old.Name))throw new IOException($"新模板缺少原 USER CODE 区块 {old.Name}，请先迁移其中代码。");
        return Replace(b=>previous.blocks.FirstOrDefault(x=>x.Name==b.Name)?.Body??b.Body);
    }

    private string Replace(Func<Block,string> body)
    {
        string result=contents;
        foreach(var block in blocks.AsEnumerable().Reverse())result=result[..block.Start]+body(block)+result[block.End..];
        return result;
    }
}
