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
    static readonly BoundedCache<(string,long,string,long),Lazy<Schema>> Schemas=new(64);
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
                // Old F4 artwork used literal "null" as a second unused binding.
                // Retain a single real field only, never treat a composite expression as one key.
                var single=(field??"").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                    .Where(x=>!CI.Equals(x,"null")).Distinct(CI).ToArray();
                if(!string.IsNullOrEmpty(id)&&single.Length==1)signals[id]=single[0];
            }
            var disabled=new HashSet<string>(CI);
            foreach(var rp in p.Descendants().Where(x=>x.Name.LocalName=="RefParameter"))
                foreach(var pv in rp.Elements().Where(x=>x.Name.LocalName=="PossibleValue"&&CI.Equals((string?)x.Attribute("Action"),"Disable")))
                    disabled.Add((string?)rp.Attribute("Name")+"|"+(string?)rp.Attribute("DefaultValue")+"|"+(string?)pv.Attribute("Value")+"|"+((string?)pv.Attribute("Condition")??pv.Elements().FirstOrDefault(x=>x.Name.LocalName=="Condition")?.Attribute("Expression")?.Value??""));
            return new Schema(flags,signals,disabled);
        })).Value;
    }

    // Conditions are immutable metadata; parse once across edits, but evaluate the
    // leaves against the current transaction (never cache per-project truth values).
    // The cap bounds memory over large chip catalogs; it does not prune options.
    enum PredicateKind { Unknown,Flag,Compare,Not,And,Or }
    sealed record Predicate(PredicateKind Kind,string A="",string B="",string Operator="",Predicate? Left=null,Predicate? Right=null)
    {
        public bool? Eval(Func<string,string?> val,Func<string,bool?> flag)
        {
            switch(Kind){
                case PredicateKind.Flag:return flag(A);
                case PredicateKind.Not:return !Left!.Eval(val,flag);
                case PredicateKind.And:{
                    var l=Left!.Eval(val,flag);if(l==false)return false;
                    var r=Right!.Eval(val,flag);return r==false?false:l==true&&r==true?true:null;}
                case PredicateKind.Or:{
                    var l=Left!.Eval(val,flag);if(l==true)return true;
                    var r=Right!.Eval(val,flag);return r==true?true:l==false&&r==false?false:null;}
                case PredicateKind.Compare:{
                    var lv=val(A)??(Num(A)!=null?A:null);var rv=val(B)??B;if(lv==null)return null;
                    var ln=Num(lv);var rn=Num(rv);int? cmp=ln.HasValue&&rn.HasValue?ln.Value.CompareTo(rn.Value):null;
                    return Operator switch{"=" or "=="=>cmp.HasValue?cmp==0:CI.Equals(lv,rv),"!="=>cmp.HasValue?cmp!=0:!CI.Equals(lv,rv),
                        "<"=>cmp.HasValue?cmp<0:null,">"=>cmp.HasValue?cmp>0:null,"<="=>cmp.HasValue?cmp<=0:null,">="=>cmp.HasValue?cmp>=0:null,_=>null};}
                default:return null;
            }
        }
    }
    static readonly ConcurrentDictionary<string,Predicate> ParsedConditions=new(StringComparer.Ordinal);
    static Predicate ParseCondition(string s)
    {
        int p=0,depth=0;
        void Ws(){while(p<s.Length&&char.IsWhiteSpace(s[p]))p++;}
        bool Eat(char c){Ws();if(p>=s.Length||s[p]!=c)return false;p++;return true;}
        string Word(){Ws();int i=p;while(p<s.Length&&!char.IsWhiteSpace(s[p])&&!"()&|!<>=".Contains(s[p]))p++;return s[i..p];}
        Predicate Atom(){
            if(++depth>128)throw new FormatException();
            try{
                if(Eat('!'))return new(PredicateKind.Not,Left:Atom());
                if(Eat('(')){var a=Or();if(!Eat(')'))throw new FormatException();return a;}
                var l=Word();if(l.Length==0)throw new FormatException();
                Ws();int start=p;while(p<s.Length&&"!<>=".Contains(s[p]))p++;
                if(start==p)return new(PredicateKind.Flag,l);
                string op=s[start..p];var r=Word();if(r.Length==0)throw new FormatException();
                return new(PredicateKind.Compare,l,r,op);
            }finally{depth--;}
        }
        Predicate And(){var l=Atom();while(Eat('&')){Eat('&');l=new(PredicateKind.And,Left:l,Right:Atom());}return l;}
        Predicate Or(){var l=And();while(Eat('|')){Eat('|');l=new(PredicateKind.Or,Left:l,Right:And());}return l;}
        try{var x=Or();Ws();return p==s.Length?x:new(PredicateKind.Unknown);}
        catch(FormatException){return new(PredicateKind.Unknown);}
    }
    internal static bool? Expression(string s,Func<string,string?> val,Func<string,bool?> flag)
    {
        s=s.Trim();if(s.Length==0)return true;
        if(!ParsedConditions.TryGetValue(s,out var predicate)){
            predicate=ParseCondition(s);
            if(ParsedConditions.Count<8192)ParsedConditions.TryAdd(s,predicate);
        }
        return predicate.Eval(val,flag);
    }
}
