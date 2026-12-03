using System;
using System.Threading.Tasks;
using Windows.Foundation;

// WinRT await support for .NET Framework, mirroring the interop approach of
// the user's original layer-display app (LayerReceiver.cs): .NET Framework
// has no built-in GetAwaiter for IAsyncOperation<T>, so this extension method
// supplies one (the C# await pattern picks up extension GetAwaiter methods).
// It lives in the global namespace, like the original, so it is in scope at
// every await site without extra using directives.
internal static class WinRtAwait
{
    public static System.Runtime.CompilerServices.TaskAwaiter<T> GetAwaiter<T>(
        this IAsyncOperation<T> operation)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        operation.Completed = (result, status) =>
        {
            try { completion.TrySetResult(result.GetResults()); }
            catch (Exception ex) { completion.TrySetException(ex); }
        };
        return completion.Task.GetAwaiter();
    }

    public static System.Runtime.CompilerServices.TaskAwaiter GetAwaiter(
        this IAsyncAction action)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        action.Completed = (result, status) =>
        {
            try
            {
                result.GetResults();
                completion.TrySetResult(true);
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        };
        return ((Task)completion.Task).GetAwaiter();
    }
}
