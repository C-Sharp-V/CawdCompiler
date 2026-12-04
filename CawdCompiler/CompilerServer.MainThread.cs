namespace CSharpV.Cawd.Compiler;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using CSharpV.Cawd.Interface;
using CSharpV.StrykerTools;

/// <content>
/// Contains the loop of the main thread.
/// </content>
internal sealed partial class CompilerServer
{
    // An exception in the loop is discarded, and the loop restarts at the next run. Since waiting is the first step, the loop fails at most once every LoopDelay.
    private void RunMainLoop()
    {
        TimeSpan Timeout = TimeSpan.FromSeconds(settings.Timeout);
        Stopwatch InactivityStopwatch = Stopwatch.StartNew();
        Queue<RequestBuffer> RequestQueue = new();

        while (true)
        {
            TimeSpan SleepDuration = LoopDelay.Sleep();
            Debug.Assert(SleepDuration == LoopDelay, "The thread sleeps for the provided duration.");

            if (ThreadBusy)
            {
                InactivityStopwatch.Restart();
                ThreadBusy = false;
            }

            if (InactivityStopwatch.IsTimedOut(Timeout))
            {
                ExitRequested = true;
                return;
            }

            try
            {
                InspectPipes(RequestQueue);

                if (RequestQueue.Count > 0)
                    InactivityStopwatch.Restart();

                FillRequestTable(RequestQueue);
            }
            catch (Exception args) when (args is not OutOfMemoryException)
            {
                // The specification requires the loop to discard exceptions.
            }
        }
    }

    private void InspectPipes(Queue<RequestBuffer> requestQueue)
    {
        foreach (ClientPipe Pipe in PipeList)
        {
            PipeOwner Owner = OwnerTable[Pipe.Name];

            if (Owner == PipeOwner.None)
                ReconnectPipe(Pipe);
            else if (Owner == PipeOwner.Main)
                ReadPipe(Pipe, requestQueue);
        }
    }

    // If the pipe can't be created again, the next loop tries again.
    private void ReconnectPipe(ClientPipe pipe)
    {
        try
        {
            pipe.Reconnect();
            OwnerTable[pipe.Name] = PipeOwner.Main;
        }
        catch (Exception args) when (args is not OutOfMemoryException)
        {
            // The pipe stays disconnected.
        }
    }

    // A client that disconnects before the header of its request is complete, or that sends an invalid length, is disconnected, and the pipe is reconnected in the next loop.
    private void ReadPipe(ClientPipe pipe, Queue<RequestBuffer> requestQueue)
    {
        try
        {
            if (pipe.TryReadHeader(out BufferBlock? Header, out int DataLength))
            {
                Debug.Assert(Header is not null);
                requestQueue.Enqueue(new RequestBuffer(pipe, Header, DataLength));
            }
        }
        catch (Exception args) when (args is not OutOfMemoryException)
        {
            OwnerTable[pipe.Name] = PipeOwner.None;

            // Stryker disable once Statement : The next loop disconnects the client, unless the compiler stops for inactivity in between.
            pipe.Disconnect();
        }
    }

    // A new request replaces the one with the same compilation ID that no compilation thread has grabbed yet. The pipe of the replaced request is disconnected, so that its client knows the request was dropped.
    private void FillRequestTable(Queue<RequestBuffer> requestQueue)
    {
        while (requestQueue.TryDequeue(out RequestBuffer? Request))
        {
            long CompilationId = Request.Header.CompilationId;

            if (RequestTable.TryRemove(CompilationId, out RequestBuffer? ReplacedRequest))
                OwnerTable[ReplacedRequest.Pipe.Name] = PipeOwner.None;

            OwnerTable[Request.Pipe.Name] = PipeOwner.Compilation;
            RequestTable[CompilationId] = Request;
        }
    }
}
