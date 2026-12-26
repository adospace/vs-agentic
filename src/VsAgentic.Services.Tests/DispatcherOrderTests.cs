using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using VsAgentic.UI.ViewModels;
using Xunit;

namespace VsAgentic.Services.Tests;

public class DispatcherOrderTests
{
    [Fact]
    public void Await_started_by_input_passes_posted_events()
        => Assert.Equal(new[] { "turn end", "last text" }, RunTurn(waitForEvents: false));

    [Fact]
    public void Turn_end_waits_for_posted_events()
        => Assert.Equal(new[] { "last text", "turn end" }, RunTurn(waitForEvents: true));

    [Fact]
    public void Wait_ends_when_the_dispatcher_has_shut_down()
        => OnDispatcherThread(dispatcher =>
        {
            dispatcher.InvokeShutdown();
            Assert.True(DispatcherOrder.PostedEventsAsync(dispatcher).Wait(TimeSpan.FromSeconds(10)));
        });

    /// <summary>
    /// A turn that posts its last text and ends before the UI thread is free.
    /// </summary>
    private static List<string> RunTurn(bool waitForEvents)
    {
        var order = new List<string>();
        OnDispatcherThread(dispatcher =>
        {
            var turn = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var frame = new DispatcherFrame();

            async Task SendAsync()
            {
                await turn.Task;
                if (waitForEvents)
                    await DispatcherOrder.PostedEventsAsync(dispatcher);
                order.Add("turn end");
            }

            // WPF runs the handler of a key press or a click like this.
            Task sending = null!;
            dispatcher.Invoke(() => { sending = SendAsync(); }, DispatcherPriority.Send);

            // The UI thread is busy here until both have been posted.
            Task.Run(() =>
            {
                dispatcher.BeginInvoke(new Action(() => order.Add("last text")));
                turn.SetResult(true);
            }).Wait();
            Thread.Sleep(200);

            dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Assert.True(sending.IsCompleted);
        });
        return order;
    }

    private static void OnDispatcherThread(Action<Dispatcher> body)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            try { body(dispatcher); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
            finally { dispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }
}
