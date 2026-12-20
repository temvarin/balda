using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Balda.Client.Services;

public sealed record PushEnvironmentInfo(bool Supported, bool IsIos, bool IsStandalone, string Permission);
public sealed record BrowserPushSubscription(string Endpoint, string P256dh, string Auth);

public sealed class BaldaJsInterop(IJSRuntime jsRuntime) : IAsyncDisposable
{
    private readonly Lazy<Task<IJSObjectReference>> _moduleTask = new(
        () => jsRuntime.InvokeAsync<IJSObjectReference>("import", "./js/balda-interop.js").AsTask());

    public async Task ShowModalAsync(ElementReference dialog)
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("showModalDialog", dialog);
    }

    public async Task CloseDialogAsync(ElementReference dialog)
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("closeDialog", dialog);
    }

    public async Task<string> GetColorSchemeAsync()
    {
        var module = await _moduleTask.Value;
        return await module.InvokeAsync<string>("getColorSchemePreference");
    }

    public async Task SetColorSchemeAsync(string preference)
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("setColorSchemePreference", preference);
    }

    public async Task BindStorageThemeSyncAsync()
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("bindStorageThemeSync");
    }

    public async Task AttachBoardPointerTracingAsync<T>(ElementReference grid, DotNetObjectReference<T> dotNetRef)
        where T : class
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("attachBoardPointerTracing", grid, dotNetRef);
    }

    public async Task DetachBoardPointerTracingAsync(ElementReference grid)
    {
        if (!_moduleTask.IsValueCreated) return;
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("detachBoardPointerTracing", grid);
    }

    public async Task AttachResumeListenerAsync<T>(DotNetObjectReference<T> dotNetRef)
        where T : class
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("attachResumeListener", dotNetRef);
    }

    public async Task DetachResumeListenerAsync()
    {
        if (!_moduleTask.IsValueCreated) return;
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("detachResumeListener");
    }

    public async Task AnnounceAsync(string message)
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("announce", message);
    }

    public async Task<PushEnvironmentInfo> GetPushEnvironmentAsync()
    {
        var module = await _moduleTask.Value;
        return await module.InvokeAsync<PushEnvironmentInfo>("getPushEnvironment");
    }

    public async Task<string?> GetExistingPushEndpointAsync()
    {
        var module = await _moduleTask.Value;
        return await module.InvokeAsync<string?>("getExistingPushEndpoint");
    }

    public async Task<BrowserPushSubscription?> SubscribeWebPushAsync(string vapidPublicKey)
    {
        var module = await _moduleTask.Value;
        return await module.InvokeAsync<BrowserPushSubscription?>("subscribeWebPush", vapidPublicKey);
    }

    public async Task<string?> UnsubscribeWebPushAsync()
    {
        var module = await _moduleTask.Value;
        return await module.InvokeAsync<string?>("unsubscribeWebPush");
    }

    public async Task ScrollToBottomAsync(ElementReference element)
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("scrollToBottom", element);
    }

    public async Task AttachChatEnterSubmitAsync<T>(ElementReference textarea, DotNetObjectReference<T> dotNetRef)
        where T : class
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("attachChatEnterSubmit", textarea, dotNetRef);
    }

    public async Task DetachChatEnterSubmitAsync(ElementReference textarea)
    {
        if (!_moduleTask.IsValueCreated) return;
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("detachChatEnterSubmit", textarea);
    }

    public async Task<string?> GetLastReadChatIdAsync(string gameId, int viewerSlot)
    {
        var module = await _moduleTask.Value;
        return await module.InvokeAsync<string?>("getLastReadChatId", gameId, viewerSlot);
    }

    public async Task SetLastReadChatIdAsync(string gameId, int viewerSlot, string messageId)
    {
        var module = await _moduleTask.Value;
        await module.InvokeVoidAsync("setLastReadChatId", gameId, viewerSlot, messageId);
    }

    public async ValueTask DisposeAsync()
    {
        if (_moduleTask.IsValueCreated)
        {
            var module = await _moduleTask.Value;
            await module.DisposeAsync();
        }
    }
}
