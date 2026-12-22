// parents: @.frostline/graph/m-script-output.xml
using System.Text;
using global::RWH.Protocol;

namespace RWHRuntime;

internal sealed class Router(TextWriter original,string channel) : TextWriter
{
    internal sealed class Sink(Wire wire)
    {
        bool closed;
        public void Close(){ lock(this) closed=true; }
        public void Write(string type,string text)
        {
            lock(this)
            {
                if(closed) return;
                try { wire.Send(type,new {text}).GetAwaiter().GetResult(); }
                catch(Exception e) when(e is IOException or ObjectDisposedException) { closed=true; }
            }
        }
    }
    internal static readonly AsyncLocal<Sink?> Output=new();
    public override Encoding Encoding=>original.Encoding;
    public override void Write(char value)=>Write(value.ToString());
    public override void Write(char[] buffer,int index,int count)=>Write(new string(buffer,index,count));
    public override void Write(string? value)
    {
        if(Output.Value is { } sink) { if(value!=null) sink.Write(channel,value); }
        else original.Write(value);
    }
    public override void Flush()=>original.Flush();
}
