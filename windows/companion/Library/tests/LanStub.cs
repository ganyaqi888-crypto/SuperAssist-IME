using System;
using System.Threading;
using System.Threading.Tasks;
namespace SuperAssist;
internal static class LanAttachments
{
    internal static Func<LibraryItem,string,CancellationToken,Task>? SendFileAsync {get;set;}
    internal static Func<LibraryItem,string,CancellationToken,Task>? ReceiveFileAsync {get;set;}
    internal static Func<string[],CancellationToken,Task>? ExpireAsync {get;set;}
}
