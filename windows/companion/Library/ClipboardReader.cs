#nullable enable
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SuperAssist;

public sealed partial class LibraryPanel
{
    // User-initiated read only. Local uses the same cache and bound cloud as the
    // attachments page. Never start a sync, switch channels or change grants.
    internal async Task DownloadClipboardAttachmentAsync(LibraryItem item,CancellationToken ct)
    {
        if(demo || disposed || item.Hash.Length==0)throw new InvalidDataException();
        using var request=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token,ct);
        ct=request.Token;
        var inbox=stores[1];
        await writes.WaitAsync(ct);
        try
        {
            await Task.Run(async ()=>{
                var state=inbox.Read();
                if(string.IsNullOrEmpty(state.Binding) || state.Binding!=Binding() ||
                    !state.Heads().Any(x=>x.Revision==item.Revision && x.Hash==item.Hash))
                    throw new InvalidDataException();
                await Local(inbox,item,ct);
                if(state.Binding!=Binding())throw new InvalidDataException();
            },ct);
        }
        finally{writes.Release();}
    }
}
