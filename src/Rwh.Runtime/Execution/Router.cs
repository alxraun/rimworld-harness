// parents: @.frostline/graph/m-script-output.xml
using System.Text;
using System.Threading.Channels;
using global::Rwh.Protocol;

namespace RwhRuntime;

internal sealed class Router(TextWriter original,string channel) : TextWriter
{
    // Never wait for a client on the game thread. One reader preserves ordering across
    // both streams. Refuse overflow explicitly instead of reporting truncated success.
    internal sealed class Sink
    {
        const int MaxPendingChars = 16 * 1024 * 1024;
        const int ChunkChars = 64 * 1024;
        readonly Channel<(string Type,string Text)> queue = Channel.CreateBounded<(string,string)>(
            new BoundedChannelOptions(8192) { SingleReader = true });
        readonly Task drain;
        readonly CancellationTokenSource execution;
        int pending;
        bool closed;
        bool overflow;

        public Sink(Wire wire, CancellationTokenSource execution)
        {
            this.execution = execution;
            drain = Drain(wire);
        }

        public void Write(string type,string text)
        {
            lock (queue)
            {
                if (closed || text.Length == 0) return;
                if (Interlocked.Add(ref pending, text.Length) <= MaxPendingChars && queue.Writer.TryWrite((type,text))) return;
                overflow = closed = true;
                queue.Writer.TryComplete();
                _ = execution.CancelAsync();
            }
        }

        async Task Drain(Wire wire)
        {
            try
            {
                await foreach (var (type,value) in queue.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    for (int i = 0; i < value.Length;)
                    {
                        int count = Math.Min(ChunkChars,value.Length-i);
                        if (i+count < value.Length && char.IsHighSurrogate(value[i+count-1])) count--;
                        await wire.Send(type,new { text=value.Substring(i,count) }).ConfigureAwait(false);
                        i += count;
                    }
                    Interlocked.Add(ref pending,-value.Length);
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                lock (queue) closed = true;
                _ = execution.CancelAsync();
                throw;
            }
        }

        public async Task CloseAsync()
        {
            lock (queue)
            {
                closed = true;
                queue.Writer.TryComplete();
            }
            await drain.ConfigureAwait(false);
            if (overflow) throw new IOException("Script output exceeded the pending output limit.");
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
