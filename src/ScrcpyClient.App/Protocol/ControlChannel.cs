using System.Threading.Channels;
using System.IO;

namespace ScrcpyClient.Protocol;

public sealed class ControlChannel : IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly Channel<byte[]> _sendQueue;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _sendTask;
    private readonly Task _recvTask;
    private ulong _clipboardSequence;
    private bool _disposed;

    public event Action<string>? ClipboardReceived;
    public event Action<ulong>? ClipboardAcknowledged;
    public event Action<Exception>? Faulted;

    public ControlChannel(Stream stream)
    {
        _stream = stream;
        _sendQueue = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

        _sendTask = Task.Run(SendLoopAsync);
        _recvTask = Task.Run(ReceiveLoopAsync);
    }

    public void Enqueue(byte[] serializedMessage)
    {
        if (_disposed)
            return;
        _sendQueue.Writer.TryWrite(serializedMessage);
    }

    public void SendKeyEvent(
        AndroidKeyEventAction action,
        AndroidKeycode keycode,
        uint repeat = 0,
        AndroidMetaState metaState = AndroidMetaState.None)
    {
        Enqueue(ControlMessageSerializer.SerializeInjectKeycode(action, keycode, repeat, metaState));
    }

    public void TapKey(AndroidKeycode keycode, AndroidMetaState metaState = AndroidMetaState.None)
    {
        SendKeyEvent(AndroidKeyEventAction.Down, keycode, 0, metaState);
        SendKeyEvent(AndroidKeyEventAction.Up, keycode, 0, metaState);
    }

    public void SendText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;
        Enqueue(ControlMessageSerializer.SerializeInjectText(text));
    }

    public void SendTouch(
        AndroidMotionEventAction action,
        ulong pointerId,
        int x,
        int y,
        ushort screenWidth,
        ushort screenHeight,
        float pressure,
        AndroidMotionEventButtons actionButton,
        AndroidMotionEventButtons buttons)
    {
        Enqueue(ControlMessageSerializer.SerializeInjectTouchEvent(
            action, pointerId, x, y, screenWidth, screenHeight, pressure, actionButton, buttons));
    }

    public void SendScroll(
        int x,
        int y,
        ushort screenWidth,
        ushort screenHeight,
        float hScroll,
        float vScroll,
        AndroidMotionEventButtons buttons = AndroidMotionEventButtons.None)
    {
        Enqueue(ControlMessageSerializer.SerializeInjectScrollEvent(
            x, y, screenWidth, screenHeight, hScroll, vScroll, buttons));
    }

    public void SendBackOrScreenOn()
    {
        Enqueue(ControlMessageSerializer.SerializeBackOrScreenOn(AndroidKeyEventAction.Down));
        Enqueue(ControlMessageSerializer.SerializeBackOrScreenOn(AndroidKeyEventAction.Up));
    }

    public void SetDisplayPower(bool on)
    {
        Enqueue(ControlMessageSerializer.SerializeSetDisplayPower(on));
    }

    public void RotateDevice()
    {
        Enqueue(ControlMessageSerializer.SerializeSimple(ControlMessageType.RotateDevice));
    }

    public void ResetVideo()
    {
        Enqueue(ControlMessageSerializer.SerializeSimple(ControlMessageType.ResetVideo));
    }

    public void ExpandNotificationPanel()
    {
        Enqueue(ControlMessageSerializer.SerializeSimple(ControlMessageType.ExpandNotificationPanel));
    }

    public void ExpandSettingsPanel()
    {
        Enqueue(ControlMessageSerializer.SerializeSimple(ControlMessageType.ExpandSettingsPanel));
    }

    public void CollapsePanels()
    {
        Enqueue(ControlMessageSerializer.SerializeSimple(ControlMessageType.CollapsePanels));
    }

    public void SetClipboard(string text, bool paste)
    {
        ulong seq = Interlocked.Increment(ref _clipboardSequence);
        Enqueue(ControlMessageSerializer.SerializeSetClipboard(seq, paste, text));
    }

    public void GetClipboard(CopyKey copyKey = CopyKey.None)
    {
        Enqueue(ControlMessageSerializer.SerializeGetClipboard(copyKey));
    }

    private async Task SendLoopAsync()
    {
        try
        {
            var reader = _sendQueue.Reader;
            while (await reader.WaitToReadAsync(_cts.Token).ConfigureAwait(false))
            {
                while (reader.TryRead(out var msg))
                {
                    await _stream.WriteAsync(msg, _cts.Token).ConfigureAwait(false);
                }
                await _stream.FlushAsync(_cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            if (!_disposed)
                Faulted?.Invoke(ex);
        }
    }

    private async Task ReceiveLoopAsync()
    {
        try
        {
            while (!_cts.Token.IsCancellationRequested)
            {
                var msg = await DeviceMessageReader.ReadNextAsync(_stream, _cts.Token).ConfigureAwait(false);
                if (msg is null)
                    break;

                switch (msg.Type)
                {
                    case DeviceMessageType.Clipboard when msg.ClipboardText is not null:
                        ClipboardReceived?.Invoke(msg.ClipboardText);
                        break;
                    case DeviceMessageType.AckClipboard:
                        ClipboardAcknowledged?.Invoke(msg.AckSequence);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            if (!_disposed)
                Faulted?.Invoke(ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        _sendQueue.Writer.TryComplete();
        await _cts.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(_sendTask, _recvTask).ConfigureAwait(false); } catch { }
        _cts.Dispose();
    }
}
