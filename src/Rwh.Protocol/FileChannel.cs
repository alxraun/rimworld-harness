// parents: @.frostline/graph/m-transport.xml
using System.Security.Cryptography;
using System.Text;

namespace Rwh.Protocol;

// One flat queue per endpoint. Only the first client frame is discoverable.
// Every other filename is derived locally from a validated ID and sequence.
internal sealed class FileChannel : IDisposable
{
    readonly string prefix, outgoing, incoming;
    readonly IDisposable lease;
    readonly bool server;
    readonly byte[] key;
    readonly QueueDirectory queue;
    int sent, received;
    const int Window=16;
    public const int MaxBytes=16*1024*1024;

    internal FileChannel(string directory,string id,string token,QueueDirectory? listener=null)
    {
        server=listener!=null;
        prefix=id;
        outgoing=prefix+(server?".s":".c");
        incoming=prefix+(server?".c":".s");
        key=HMACSHA256.HashData(Encoding.UTF8.GetBytes(token),Encoding.ASCII.GetBytes(id));
        queue=listener??new QueueDirectory(directory);
        try
        {
            IDisposable? handle=null;
            queue.Reserve(0,()=>handle=queue.Lease(outgoing+".lock"));
            lease=handle!;
        }
        catch { if(!server) queue.Dispose();throw; }
    }

    bool PeerAlive()=>queue.Alive(incoming+".lock");

    public void Dispose()
    {
        lease.Dispose();
        queue.Delete(outgoing+".lock");
        if(server) return;
        try
        {
            // A client can abandon a partial handshake or an unread window.
            queue.Delete(prefix+".pending");
            queue.Delete(prefix+".claimed");
            for(int i=Math.Max(0,sent-Window);i<sent;i++) queue.Delete(outgoing+i);
            for(int i=received;i<received+Window;i++) queue.Delete(incoming+i);
        }
        finally { queue.Dispose(); }
    }

    byte[] Tag(bool fromServer,int index,byte[] payload)
    {
        using var mac=IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256,key);
        mac.AppendData(Encoding.ASCII.GetBytes((fromServer?"s":"c")+index+":"));
        mac.AppendData(payload);
        return mac.GetHashAndReset();
    }

    public async Task Write(byte[] payload,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        while(sent>=Window && queue.Exists(outgoing+(sent-Window)))
        {
            if(!PeerAlive()) throw new EndOfStreamException();
            await Task.Delay(5,ct).ConfigureAwait(false);
        }
        string path=!server && sent==0?prefix+".pending":outgoing+sent;
        string temp=path+".new";
        byte[] tag=Tag(server,sent,payload);
        queue.Reserve(payload.Length+tag.Length,()=>
        {
            ct.ThrowIfCancellationRequested();
            var file=queue.Create(temp);
            try
            {
                using(file)
                {
                    file.Write(tag);
                    file.Write(payload);
                }
                ct.ThrowIfCancellationRequested();
                queue.Move(temp,path);
                sent++; Log.Debug("frame.sent",("id",prefix),("seq",sent-1),("bytes",payload.Length));
            }
            finally { queue.Delete(temp); }
        });
    }

    public async Task<byte[]> Read(CancellationToken ct)
    {
        string path=server && received==0?prefix+".claimed":incoming+received;
        int delay=2;
        while(!queue.Exists(path))
        {
            ct.ThrowIfCancellationRequested();
            if((server || received>0) && !PeerAlive())
            {
                if(queue.Exists(path)) break; // Final frame was published before close.
                throw new EndOfStreamException("IPC peer disconnected");
            }
            await Task.Delay(delay,ct).ConfigureAwait(false);
            delay=Math.Min(40,delay*2);
        }
        ct.ThrowIfCancellationRequested();
        byte[] data;
        try
        {
            using var file=queue.Read(path);
            long length=file.CanSeek?file.Length:0;
            if(length is <33 or >MaxBytes+33) throw new IOException("Invalid IPC frame size");
            int size=(int)length-32;
            byte[] tag=new byte[32];
            file.ReadExactly(tag);
            data=new byte[size];
            file.ReadExactly(data);
            if(!CryptographicOperations.FixedTimeEquals(tag,Tag(!server,received,data)))
                throw new IOException("Invalid IPC authentication");
        }
        finally { queue.Delete(path); }
        received++; Log.Debug("frame.received",("id",prefix),("seq",received-1),("bytes",data.Length));
        return data;
    }

    public async Task Drain()
    {
        // Give a stopping CLI time to consume the last reply before stand cleanup.
        for(int i=0;sent>0 && i<100 && queue.Exists(outgoing+(sent-1)) && PeerAlive();i++)
            await Task.Delay(10).ConfigureAwait(false);
    }
}
