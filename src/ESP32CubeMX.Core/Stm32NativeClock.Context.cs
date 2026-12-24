using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
namespace ESP32CubeMX.Core;

public static partial class Stm32NativeClock
{
    static readonly StringComparer CI=StringComparer.OrdinalIgnoreCase;
    static decimal? Num(string? s)=>decimal.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:null;
    static string F(decimal n)=>n.ToString("0.####################",CultureInfo.InvariantCulture);
    sealed record FlagRef(string Field,string Value);
    sealed record Schema(IReadOnlyDictionary<string,List<FlagRef>> Flags,IReadOnlyDictionary<string,string> Signals,HashSet<string> DisabledChoices);
    static readonly ConcurrentDictionary<(string,long,string,long),Lazy<Schema>> Schemas=new();
    static Schema ReadSchema(string profile,string graph)
    {
        var k=(profile,File.GetLastWriteTimeUtc(profile).Ticks,graph,File.GetLastWriteTimeUtc(graph).Ticks);
        return Schemas.GetOrAdd(k,_=>new(()=> {
            var flags=new Dictionary<string,List<FlagRef>>(CI);var signals=new Dictionary<string,string>(CI);
            // XDocument.Load(path) prohibits external entities. Read only the two installed descriptors.
            var p=XDocument.Load(profile);
            foreach(var f in p.Descendants().Where(x=>x.Name.LocalName=="RefParameter"))
            foreach(var v in f.Elements().Where(x=>x.Name.LocalName=="PossibleValue"))
            foreach(var flag in ((string?)v.Attribute("Semaphore")??"").Split([',',';',' '],StringSplitOptions.RemoveEmptyEntries))
            {
                if(!flags.TryGetValue(flag,out var refs))flags[flag]=refs=[];
                var item=new FlagRef((string?)f.Attribute("Name")??"",(string?)v.Attribute("Value")??"");
                if(!refs.Contains(item))refs.Add(item);
            }
            foreach(var s in XDocument.Load(graph).Descendants().Where(x=>x.Name.LocalName=="Signal"))
            {
                var id=(string?)s.Attribute("id");var field=(string?)s.Attribute("refParameter");
                if(!string.IsNullOrEmpty(id)&&!string.IsNullOrEmpty(field))signals[id]=field;
            }
            var disabled=new HashSet<string>(CI);
            foreach(var rp in p.Descendants().Where(x=>x.Name.LocalName=="RefParameter"))
                foreach(var pv in rp.Elements().Where(x=>x.Name.LocalName=="PossibleValue"&&CI.Equals((string?)x.Attribute("Action"),"Disable")))
                    disabled.Add((string?)rp.Attribute("Name")+"|"+(string?)rp.Attribute("DefaultValue")+"|"+(string?)pv.Attribute("Value")+"|"+((string?)pv.Attribute("Condition")??pv.Elements().FirstOrDefault(x=>x.Name.LocalName=="Condition")?.Attribute("Expression")?.Value??""));
            return new Schema(flags,signals,disabled);
        })).Value;
    }

    // RCC metadata expresses ordered defaults and limits as comparisons, declared semaphore
    // names and three-valued Boolean logic. Unknown product/middleware predicates stay unknown.
    internal static bool? Expression(string s,Func<string,string?> val,Func<string,bool?> flag)
    {
        s=s.Trim(); if(s.Length==0)return true;int p=0;
        void Ws(){while(p<s.Length&&char.IsWhiteSpace(s[p]))p++;}
        bool Eat(char c){Ws();if(p>=s.Length||s[p]!=c)return false;p++;return true;}
        string Word(){Ws();int i=p;while(p<s.Length&&!char.IsWhiteSpace(s[p])&&!"()&|!<>=".Contains(s[p]))p++;return s[i..p];}
        bool? Atom(){
            if(Eat('!'))return !Atom();
            if(Eat('(')){var a=Or();if(!Eat(')'))throw new FormatException();return a;}
            var l=Word();if(l.Length==0)throw new FormatException();
            Ws();int a0=p;while(p<s.Length&&"!<>=".Contains(s[p]))p++;if(a0==p)return flag(l);
            string op=s[a0..p];var r=Word();if(r.Length==0)throw new FormatException();
            var lv=val(l)??(Num(l)!=null?l:null);var rv=val(r)??r;if(lv==null)return null;
            var ln=Num(lv);var rn=Num(rv);int? cmp=(ln.HasValue&&rn.HasValue)?ln.Value.CompareTo(rn.Value):null;
            return op switch{"=" or "=="=>cmp.HasValue?cmp==0:CI.Equals(lv,rv),"!="=>cmp.HasValue?cmp!=0:!CI.Equals(lv,rv),
                "<"=>cmp.HasValue?cmp<0:null,">"=>cmp.HasValue?cmp>0:null,"<="=>cmp.HasValue?cmp<=0:null,">="=>cmp.HasValue?cmp>=0:null,_=>null};
        }
        bool? And(){var l=Atom();while(Eat('&')){Eat('&');var r=Atom();l=l==false||r==false?false:l==true&&r==true?true:null;}return l;}
        bool? Or(){var l=And();while(Eat('|')){Eat('|');var r=And();l=l==true||r==true?true:l==false&&r==false?false:null;}return l;}
        try{var x=Or();Ws();return p==s.Length?x:null;}catch(FormatException){return null;}
    }
}