# Contract Analysis With Dafny - Compiler - Specifications

This is the specification document for the compiler application that is part of the Contract Analysis With Dafny (CAWD) toolchain.

## Summary

This section is informative only. It provides some context.

The CAWD compiler is a background process used by other processes when they need to verify a C# code base. There is at most one instance (per user) of the compiler at any given time. It is started on demand and ends after some inactive time, in a way similar to the VBCSCompiler process that Visual Studio launches.

It is packaged as an executable for the x64 platforms supported by .NET 10 (Windows, Linux and macOS).

The CAWD compiler communicates with other processes using pipes in both directions. These clients can either wait for the result or, in the case of analyzers in an IDE such as Visual Studio, let the CAWD compiler run on its own. Once the client has read the result of a compilation and disconnected, the compiler writes a short summary in a file, triggering analyzers to present the result to the user.

## Architecture

The CAWD compiler uses the `McMaster.Extensions.CommandLineUtils` package to parse the command line arguments.

The compiler runs with the Roslyn assemblies of the C#V compiler, from the `C-Sharp-V.Compilers.Toolset` package, instead of the stock assemblies that the CawdEngine library references. The engine parses the code base with the Roslyn assemblies loaded by the compiler, whatever the client was built with, and the stock ones don't support the `implies` and `old` operators of C#V. The version of the toolset is based on the version of Roslyn that the engine references, and both are updated together.

The compiler operates in a toolchain along with the following components:
+ The CawdTranslation library translates C# to Dafny.
+ The CawdEngine library takes a code base, uses the CawdTranslation library to translate it, runs the Dafny compiler and converts errors in Dafny format to make them point to the corresponding C# code.
+ The CawdBuilder is an application that is run during an MSBuild compilation step. It launches the compiler (if necessary), sends the code through a pipe, waits for the result on a client pipe and finally prints warnings and errors on the console.
+ The CawdAnalyzer library isolates the C#V analyzer from the details of communicating with the CAWD compiler, and works like the CawdBuilder, except that it doesn't wait for the result: it reads compilation results from the CAWD compiler when they are ready.
+ The CawdInterface library contains the code that is common to the builder, the analyzer and the compiler: launching the compiler and creating its mutex, the pipe name format, the compilation ID, the serialization of the code base and of the verification result, the frames exchanged through pipes, the notifications, the version exchange and the verification summary.

## Versioning

The CAWD compiler uses the following versions of the libraries it imports:

| Name | Version |
| ---- | ------- |
| CawdTranslation | 1.3 |
| CawdEngine | 1.0 |
| CawdInterface | 1.1 |

Note: the version of CawdTranslation is decided in the CawdEngine library. The reported version number here is informative.

The clients that the CAWD compiler accepts are determined by the version of the CawdInterface library they use (see the [Version Exchange](#version-exchange) section).

## Exit Codes

The exit code is non-zero if an error occurred, as specified in the table below.

| Name | Code | Reason |
| ---- | ---- | ------ |
| `InvalidCommandLine` | 1 | Errors reported by the `McMaster.Extensions.CommandLineUtils` package. |
| `CannotStart` | 2 | The compiler is unable to create the mutex, start a compilation thread, or is otherwise unable to get ready. |
| `CannotCreatePipe` | 3 | The compiler is unable to create one of the client pipes. |

If no error occurred the compiler is ready. It doesn't stop until it's inactive for some time and then the exit code is zero.

All exceptions in the compilation threads and the main thread are caught. Exception recovery is described in the synchronization sections.

## Command Line Options

The following optional arguments are available:
+ `--pipe-count=<n>` where `<n>` is an integer representing the number of client pipes to open. Since each client waiting for a result needs to wait on a pipe for data, this number represents the maximum number of clients that can be connected at the same time. The default value is `DefaultPipeCount`, and any `<n>` less than 1 or greater than `MaxPipeCount` is ignored, keeping the default (see the Constants section of the CAWD interface specification). A warning message is displayed on stderr in that case.
+ `--thread-count=<n>` where `<n>` is an integer representing the number of threads that compile a code base. Since each client is associated with a single compilation request, this number represents the number of clients that can compile a code base concurrently. The default value is defined at launch and depends on the computer capabilities (for example, the result of `Environment.ProcessorCount` divided by two, minimum 1). Any `<n>` less than 1 or greater than 16384 is ignored, keeping the default. A warning message is displayed on stderr in that case. Each concurrent verification runs Dafny, which uses its own default number of cores, and its solver processes: with several threads, the verifications can use more cores than the computer has. This is a known limitation of this version, and a lower `<n>` reduces the load.
+ `--timeout=<n>` where `<n>` is an integer representing the number of seconds of inactivity before exiting (see the [Inactivity](#inactivity) section). The default is 180. Any `<n>` less than 1 is ignored, keeping the default. A warning message is displayed on stderr in that case.
+ `--info` displays the information below after arguments have been processed.
  * Effective value of the number of pipes.
  * Effective value of the number of compilation threads.
  * Effective value of the inactivity timeout.
  * Whether another instance is running.

Invalid values for `<n>` are handled by the `McMaster` library. Valid values are `int` and can be accepted or ignored with a warning, as specified above.

Arguments are always validated, but if there is another instance running the current instance exits, so in practice they have no effect unless the current instance is the first one started.

`--info` is an exception. When there is no error the mutex used to manage instances (see the [Launch](#launch) section) is created (to see if another instance exists) but immediately released. The information is then displayed and the instance exits (see the [Information Option](#information-option) section). The purpose of this option is to help understand how the compiler is initialized, and to see warnings when testing a command line.

## Synchronization

The components that interact with the CAWD compiler need to synchronize with it. This section explains how the synchronization takes place from the perspective of the compiler. See the corresponding section in the specifications of these other components for the opposite perspective.

### Launch

The CAWD compiler is launched on demand, and for a given user there must be at most one instance executing at any given time. To ensure this, when an instance is launched it creates a named mutex, owned by the instance, by calling the `CreateCompilerMutex` method of the CAWD interface, which gives the name and options of the mutex, returns the mutex and sets `createdNew`. The main thread keeps the mutex until the cleanup phase, where it releases it: a mutex can only be released by the thread that owns it.
+ If the creation is successful and `createdNew` is `true` there is no other instance running.
+ If the creation is successful and `createdNew` is `false` there is another instance running, and this instance exits immediately with code zero.
+ If the creation fails the instance cannot be run for some reason and it exits with error `CannotStart`.

Since there is only one instance of the compiler running (for a given user), and no other process uses the mutex for any length of time, if the compiler crashes for some reason the system removes it, and the mutex is never stuck as created.

Informative: if a client wants to launch the compiler it can check whether the compiler is running first, with the `IsCompilerRunning` method of the CAWD interface, and only try to launch the compiler if it is not. A failure to open a client pipe might mean that the compiler was just about to stop for inactivity, in which case the client can just retry.

If the compiler is running with `--info` passed as an argument, it attempts to create the mutex normally, records whether `createdNew` is `true` or `false`, releases it if owned, then disposes it. If the creation fails the compiler exits with error `CannotStart` and does not display the associated information.

### Information Option

If the `--info` argument is provided, and no error occurred, the requested information is displayed on stdout as follows:

```
              Number of pipes: {0}
Number of compilation threads: {1}
           Inactivity timeout: {2} second(s)
  Another instance is running: {3}
```

Where `{0}` is the effective number of pipes as calculated taking `--pipe-count` into account, `{1}` is the effective number of compilation threads as calculated taking `--thread-count` into account, `{2}` is the effective timeout in seconds as calculated taking `--timeout` into account, and `{3}` is `Yes` if another instance is running, `No` otherwise.

Note that the timeout is calculated in seconds, but it might not be possible to translate it to a valid system timeout later if too large. This is not a concern for the `--info` option.

After displaying this information the compiler exits with exit code zero.

The rest of this document assumes `--info` is not provided.

### Startup

Once started, the instance does the following:
+ Creates as many client pipes as requested. Client pipes are current user only, one-to-one and bidirectional. Their input and output buffers are `PipeSize` bytes (see the Constants section of the CAWD interface specification), so that a notification, or a frame that fits within `PipeSize`, can be written without waiting for the other side to read it. A larger frame is written as the other side reads it (see the [Pipe Operations](#pipe-operations) section). The pipe name is obtained using the `GetPipeName` method of the CAWD interface. Pipes are created in reverse order, ending with `-#0`, so that clients looking for a pipe to open are certain that others have already been created.
+ Creates a single instance of the `Verifier` class of the engine, with the default `VerifierOptions`. All the compilation threads use this instance, which the engine allows to be called concurrently, so that the location of Dafny, the framework library and the references the engine may keep are shared by all the verifications. In this version, the compiler has no option to change the `VerifierOptions`.
+ Creates and starts as many compilation threads as requested.

The main thread is then used for housekeeping, and to stop the compiler if inactive for some time as specified in the [Inactivity](#inactivity) section.

### Pipe Operations

This section describes how pipes operate.

Reading without waiting is emulated by polling the `IsCompleted` of `WaitForConnectionAsync` and `ReadAsync` tasks. Pipes are opened with `PipeOptions.Asynchronous` on both sides.

Data is exchanged in frames: each request and each result is preceded with its length, so that the receiver knows exactly how many bytes to read. The format of frames, and the methods that create and read them, are defined in the Frames section of the CAWD interface specification. The size of a frame is not limited by the size of the pipe: a frame larger than `PipeSize` is written in several parts, as the other side reads them.

A request is read in two steps:
+ The main thread reads the header of the request, with no-wait calls (see the [Main Thread](#main-thread) section). The header contains the length, the version number and the compilation ID, at positions that don't change between versions (see the Frames section of the CAWD interface specification).
+ The compilation thread that grabs the request reads its data, with waiting calls (see the [Compilation Threads](#compilation-threads) section). The main thread doesn't read the data: its polling would limit how fast a large code base can be received.

When the compilation thread reads the data of a request, or writes the frame of a result, each read or write waits for at most `TransferTimeout` seconds (see the Constants section of the CAWD interface specification). If no byte is transferred in that time, the client was interrupted, and the thread handles it as an exception (see the [Compilation Threads](#compilation-threads) section). The timeout covers only the transfer itself: it doesn't start until the thread is ready to transfer data, so it doesn't depend on how long the request waited for a compilation thread or on how long the verification took.

The result sent to a client of version 1.0 is truncated to fit within `PipeSize`, since such a client cannot read a larger frame. In this case, the result includes the fact it was truncated. The result sent to a client of a later version is never truncated.

### Main Thread

The main thread is in charge of polling the client pipes and checking for inactivity. It initializes the following objects:
+ A queue of buffers, initially empty.
+ A concurrent dictionary of buffers, initially empty.
+ A concurrent dictionary associating each pipe name to an owner (`Main`, `Compilation` and `None`), initialized to `Main`.
+ An inactivity stopwatch.
+ A global boolean variable `ExitRequested` initially set to false.
+ A global boolean variable `ThreadBusy` initially set to false.

Each buffer contains:
+ The name of the pipe that was read.
+ The header of the request, as decoded by `TryGetRequestHeader`: a `BufferBlock` with an empty `Data`, and the length of the data that remains to be read.

Then the main thread runs the following loop:
+ Wait for a short delay (50ms).
+ Check `ThreadBusy`. If `true`, restart the stopwatch and reset `ThreadBusy` to false.
+ Check the stopwatch. If inactive for a time greater than the inactivity timeout, sets `ExitRequested` to true and exits the loop.
+ Inspect all client pipes:
  * Pipes with owner `None` are reconnected. If reconnecting throws an exception, the pipe is disposed and created again with the same name. If this also throws an exception, the exception is ignored and the next loop will try again. Otherwise the ownership is set to `Main`.
  * For pipes that the main thread owns, the `RequestHeaderSize` bytes of the header of the request are read with no-wait calls. The main thread never reads beyond the header. The bytes read so far are kept with the pipe until the header is complete. As soon as the first `FrameHeaderSize` bytes are read, the length is checked with `TryGetFrameLength` with `isRequest` set to `true`, so that a client that sends an invalid length is not kept waiting for the rest of the header. Once the header is complete, it is decoded with `TryGetRequestHeader`, and added to the queue as a buffer. If `TryGetFrameLength` returns `false`, the data is invalid: the pipe is disconnected and its ownership is set to `None`.
  * Pipes whose read returns 0 bytes, or throws an exception, are disconnected and their ownership is set to `None`, so that they are reconnected in the next loop. This case occurs when a client connected and just disconnected without writing any data, or before writing all of the header.
+ If the queue is not empty, restart the stopwatch. Using a queue makes this check simple, and separates cleanly the reading phase from the dictionary filling phase.
+ The queue is emptied to turn it into a dictionary:
  * The header contains a compilation ID, which is used as a key.
  * The dictionary is filled with data from the queue, emptying it.
    - First the key is removed from the dictionary. If it was present, the corresponding pipe ownership is reset to `None`.
    - Next the ownership of the pipe with the new buffer is set to `Compilation`.
    - Finally the buffer is added with that key. This way, a new buffer replaces an old one.
  * Compilation threads will grab entries in the dictionary by removing them, so unless clients send new data the dictionary is going to be emptied.

Cleanup phase:
+ The main thread waits for all compilation threads to end.
+ All client pipes are closed.
+ The instance mutex is released.
+ The compiler exits with code zero.

The main thread catches all exceptions:
+ If the exception occurred during the initialization phase the compiler exits with error code `CannotStart`, or `CannotCreatePipe` if the exception occurred while creating the client pipes.
+ If the exception occurred during execution of the loop it is just discarded, and the loop restarts the next run. Since waiting is the first step, the loop crashes at most once every 50ms.
+ The check for inactivity should not throw exceptions. If the loop keeps crashing eventually the compiler will exit for inactivity.

### Compilation Threads

Compilation threads use a stopwatch to monitor their activity.

Each compilation thread runs a loop that does the following:
+ Wait for a short delay (50ms).
+ Checks the `ExitRequested` variable. If `true` the thread exits.
+ Tries to grab a code base to verify (see below).
+ Reads the data of the request (see below).
+ Calls the CawdEngine (see below).
+ Notifies the client (see below).
+ Restarts the loop.

To grab a code base, the thread:
+ Gets the list of keys in the concurrent dictionary of buffers.
+ If the count of keys is zero, restarts the loop.
+ Otherwise, chooses one of the keys at random.
+ Then tries to remove the corresponding buffer from the dictionary. If this fails (because another compilation thread went for it first) the thread just restarts at the step of getting the list of keys.

To read the data of the request, the thread:
+ Checks the version number of the header (see the [Version Exchange](#version-exchange) section). If the version is not supported, it reads the data of the request and discards it, as it arrives, so that the client can finish writing and then read the notification. It then emits a `Rejected` notification to the client pipe, waits with a timeout of 10 seconds until the client disconnects, disconnects, sets the pipe ownership to `None` and restarts the loop.
+ Otherwise, it reads the data, until it has received the length given by `TryGetRequestHeader`. It grows its buffer as the data arrives, rather than allocating the whole length before reading, so that a corrupted length doesn't cause a large allocation.
+ In both cases, each read waits for at most `TransferTimeout` seconds (see the [Pipe Operations](#pipe-operations) section). If no byte arrives in that time, or if the client closes the pipe before the data is complete, the client was interrupted, and this is handled as an exception of the compilation thread (see below).
+ Each time data is received, the thread restarts its stopwatch and sets `ThreadBusy` to true, so that the compiler doesn't stop for inactivity while it receives a large code base.
+ Once the data is complete, the request is the `BufferBlock` of the header with the data read as its `Data`.

To call the CawdEngine, the thread:
+ Emits a `Received` notification. The stopwatch has just been restarted when the data was received, or is restarted when the result is written if the request has no data.
+ Deserializes the code base from the `Data` of the `BufferBlock` with the `DeserializeCodeBase` method of the CAWD interface. If the method throws `InvalidDataException`, the thread doesn't call the engine: the verification result has the compilation ID of the request, the `InvalidCodeBase` status and the message `The code base cannot be read: {0}`, where `{0}` is the message of the exception, and the thread goes to the step that creates the frame of the result.
+ Runs the verification (see below).
+ When `Verify` returns a result, creates the frame of the verification result with `GetVerificationResultBytes`, with `truncate` set to `true` if the `MinorVersion` of the request is 0, for a client of version 1.0, and `false` otherwise.
+ Writes a `Ready` notification followed by the frame to the client pipe. The notification and the beginning of the frame, up to `PipeSize` bytes in all, are written in a single write, so that a client normally doesn't read the notification before the frame is available. This is not guaranteed: a client must be prepared to read the frame in several parts. The rest of a frame that doesn't fit is written as the client reads it.
+ Each write waits for at most `TransferTimeout` seconds (see the [Pipe Operations](#pipe-operations) section). If the client doesn't read in that time, it was interrupted, and this is handled as an exception of the compilation thread (see below). Each time a part of the frame is written, the thread restarts its stopwatch and sets `ThreadBusy` to true.

To run the verification, the thread calls the `Verify` method of the engine in parallel with itself. The engine calls the callback given to `Verify` from the thread that called `Verify`, and while Dafny runs, from a thread of the thread pool. Writing to the client pipe in the callback could block the engine, or throw an exception in the engine when the client has disconnected. For this reason, `Verify` runs in parallel with the compilation thread, and the compilation thread is the only thread that writes to the client pipe:
+ The callback only records that the verification made progress, for example by storing the value of `Stopwatch.GetTimestamp()` with `Interlocked.Exchange`. It never blocks and never throws, as the engine requires.
+ The compilation thread creates a `CancellationTokenSource` for the verification, and starts a task that calls the `Verify` method of the engine, passing the compilation ID, the code base, the callback and the token of the source.
+ While the task is not completed, the compilation thread waits for it, for at most `BusyInterval` seconds each time (see the CAWD interface). After each wait:
  * If the callback was called since the last `Busy` notification, at least `BusyInterval` seconds have passed since that notification, and no `Busy` notification is still being written, the thread starts writing a `Busy` notification to the client pipe asynchronously, restarts its stopwatch, and sets `ThreadBusy` to true. A notification still being written is not waited for, so that a client that reads slowly never blocks the thread.
  * If writing a `Busy` notification failed, the client has disconnected: the thread cancels the token, and the engine abandons the verification and kills Dafny.
+ When the task is completed, the thread waits for the `Busy` notification still being written, if any. Then:
  * If `Verify` returned a result, the thread continues with the frame of the result.
  * If `Verify` threw `OperationCanceledException` because the thread cancelled the token, or threw another exception, the exception is handled as an exception of the compilation thread (see below): the thread disconnects the client pipe and sets its ownership to `None`.

The compiler sends `Busy` only when the engine reports activity: it doesn't send notifications to compensate for an engine that reports activity too rarely. The engine is designed to report activity sufficiently often (see the Heartbeat section of the CAWD engine specification), and a client detects a verification that no longer progresses when the notifications stop. A consequence is that if the engine no longer reports activity and the client has disconnected, no notification is written, and the compiler doesn't detect that the client is gone: the verification continues until the engine returns. This is accepted.

To send the result, the thread:
+ Waits with a timeout of 10 seconds until the client disconnects.
+ If the code base was deserialized and its `TriggerFilePath` is not the empty string, prepares a buffer containing a summary of the result and writes this summary to the file. The summary contains the compilation ID and a timestamp (see the `GenerateSummary` method in the interface). The summary triggers the analyzer to present the result to the user, so it is written only after the wait, when the analyzer has read the result. Write errors are ignored. It is the responsibility of the analyzer to provide a valid path.
+ Disconnects its end of the client pipe, and sets the pipe ownership to `None`.

The compilation thread catches all exceptions, including those thrown when writing to the client pipe:
+ If `ExitRequested` is `true`, the thread exits.
+ Otherwise the exception is discarded. If the thread holds a client pipe, it disconnects it and sets the pipe ownership to `None`.
+ The loop is restarted.

Note: two or more compilation threads could run concurrently for the same compilation ID, then write on the same file. This is not a concern: the content written is small, so writing it is fast and probably atomic. The real use of this file is that something is written on it. Even if the content is garbled, the client has the option to just discard the verification result.

### Client Side

This section describes how clients are expected to use the compiler. This is informative. For a detailed specification check the corresponding documents.

The CawdBuilder:
+ Launches the compiler if it is not running.
+ Loops over pipes until one can be opened. If none can be opened, the compiler is still starting, or all pipes are in use. Wait and retry, or abort after a suitable timeout.
+ Sends the version number, compilation ID and data to verify. A request larger than `PipeSize` is not fully written until a compilation thread reads it, which can take a while if all the threads are busy. While the write waits, the builder knows that `Received` will not come yet.
+ Loops reading their end of the pipe, handling `Received` and `Busy` until `Ready` is read.
  * `Received` indicates the compiler has started working on the code. While waiting for it the user knows whether the compiler is likely to be working on other compilations, so they know whether they should wait or cancel a build that seems stuck.
  * `Rejected` indicates a version compatibility problem. The builder can just display an error and exit.
  * `Busy` indicates that the compiler is still working on the code. If `Busy` is not received after a suitable timeout the builder can decide to abort on its own.
  * If the pipe is closed before `Ready` is received, the request was dropped: the builder fails.
  * In any case, the user can cancel a request. This closes the client end of the pipe: the next `Busy` notification the compilation thread writes fails, the thread cancels the verification and disconnects on its end, freeing the thread for another try.
+ Reads the verification result, which can arrive in several parts. If no part arrives for `TransferTimeout` seconds, the compiler was interrupted: the builder fails.
+ Exits.

The CawdAnalyzer:
+ Launches the compiler at the first opportunity.
+ Assuming the analyzer has decided it is time to verify the code:
  * Loops over pipes until one can be opened. If none can be opened, launches the compiler again and postpones verification to another time.
  * Sends the version number, compilation ID and data to verify. A request larger than `PipeSize` is written asynchronously, since the write is not complete until a compilation thread reads it.
  * Keeps the selected pipe in a dictionary keyed with the compilation ID.
+ Every time the analyzer runs, with a connection opened, it reads the connection. Note that the analyzer can manage to do that regularly with a timer, not just when the user types text.
  * `Received` indicates the compiler has started working on the code. While waiting for it the analyzer can be called with new user input, in which case it can simply close the pipe, aborting the verification.
  * `Rejected` indicates a version compatibility problem. The analyzer can just disable analysis until restarted.
  * `Busy` indicates that the compiler is still working on the code. If `Busy` is not received after a suitable timeout the analyzer can decide to abort on its own.
  * If the pipe is closed before `Ready` is received, the request was dropped: the analyzer can retry later.
  * In any case, if the analyzer aborts it will do so by closing the client end of the pipe. The next `Busy` notification the compilation thread writes fails, and the thread cancels the verification and disconnects on its end, freeing the thread for another try.
+ If `Ready` is received, reads the verification result and stores it, then disconnects. The result can arrive in several parts. The analyzer reads them as they arrive, since the compiler gives up if the analyzer doesn't read for `TransferTimeout` seconds.
+ Whenever the analyzer is called it can use the stored result to report diagnostics.

### Version Exchange

To ensure that different processes agree on the version of packages they use, clients send with their data a version number with format `Major.Minor`. The compiler accepts the data if the `IsSupported` property of the `BufferBlock` obtained from the request is `true`, and rejects it otherwise. The compatibility rule is defined in the BufferBlock section of the CAWD interface specification.

As a consequence, a client is compatible with the compiler it launches, but not necessarily with a compiler launched by another client. This is acceptable. The builder, the analyzer and the compiler are distributed in separate packages, and the projects of a user can reference different versions of them, while a single instance of the compiler serves all these projects. The version exchange handles the case where a client of a version is served by a compiler started by a project that uses another version. The client detects the `Rejected` notification and reports it to the user. The mismatch ends when the compiler stops for inactivity and a client starts its own version.

### Inactivity

Inactivity is defined as:
+ No data sent from any client. Every time the header of a request is received the main thread's stopwatch is restarted. While a compilation thread receives the data of a request, it restarts its own stopwatch (see below).
+ All compilation threads waiting for data. Every time a compilation thread stopwatch is restarted, the main thread also restarts its stopwatch at the next loop run.
