// parents: @.frostline/graph/m-transport.xml
using System.Buffers;
using System.Text.Json.Nodes;

namespace Rwh.Protocol;

// Keep bytes after LF for the next frame. Decode only complete UTF-8 frames, including
// when a multi-byte character or a pair of consecutive messages straddles a read.
internal sealed class JsonLineReader(Stream stream)
{
    internal const int MaxBytes = 16 * 1024 * 1024;
    readonly byte[] buffer = new byte[8192];
    int start, end;

    public async Task<JsonObject> Read(CancellationToken ct)
    {
        ArrayBufferWriter<byte>? partial = null;
        while (true)
        {
            if (start == end)
            {
                start = 0;
                end = await stream.ReadAsync(buffer,ct).ConfigureAwait(false);
                if (end == 0) throw new EndOfStreamException("IPC disconnected before frame terminator");
            }
            int lf = Array.IndexOf(buffer, (byte)'\n', start, end-start);
            int length = (lf < 0 ? end : lf) - start;
            if (length > MaxBytes - (partial?.WrittenCount ?? 0))
                throw new IOException("IPC frame exceeds 16 MiB");
            var chunk = buffer.AsSpan(start,length);
            start += length;
            if (lf < 0)
            {
                (partial ??= new()).Write(chunk);
                continue;
            }
            start++;
            partial?.Write(chunk);
            return JsonNode.Parse(partial == null ? chunk : partial.WrittenSpan) as JsonObject
                ?? throw new IOException("Expected an IPC object");
        }
    }
}
