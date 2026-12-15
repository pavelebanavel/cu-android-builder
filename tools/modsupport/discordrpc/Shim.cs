using System;

// Stand-in for the DiscordRPC NuGet package. QoL.Unknown ships it costura-merged on
// Windows; Unity refuses to build a managed plugin whose reference is missing, and the
// real assembly drags in Microsoft.Win32.Registry, which has no place in an Android
// player. Only the members QoL's IL actually touches are declared here, and the client
// reports "not initialized" so QoL disables rich presence instead of trying to open a
// Discord named pipe that does not exist on a phone.
namespace DiscordRPC
{
    public class BaseRichPresence
    {
        public string State { get; set; }
        public string Details { get; set; }
        public Timestamps Timestamps { get; set; }
        public Assets Assets { get; set; }
    }

    public sealed class RichPresence : BaseRichPresence
    {
        public RichPresence()
        {
        }
    }

    public class Assets
    {
        public string LargeImageKey { get; set; }
        public string LargeImageText { get; set; }
        public string SmallImageKey { get; set; }
        public string SmallImageText { get; set; }
    }

    public class Timestamps
    {
        public DateTime? Start { get; set; }
        public DateTime? End { get; set; }
    }

    public sealed class DiscordRpcClient : IDisposable
    {
        public event DiscordRPC.Events.OnErrorEvent OnError;

        public DiscordRPC.Logging.ILogger Logger { get; set; }

        public bool IsInitialized { get; private set; }

        public DiscordRpcClient(string applicationID)
        {
        }

        public DiscordRpcClient(string applicationID, int pipe, DiscordRPC.Logging.ILogger logger,
            bool autoEvents, DiscordRPC.IO.INamedPipeClient client)
        {
            Logger = logger;
        }

        public bool Initialize()
        {
            // No Discord client on Android, and no named pipe transport to reach one.
            IsInitialized = false;
            return false;
        }

        public DiscordRPC.Message.IMessage[] Invoke()
        {
            // QoL calls this only to pump the client; it ignores the returned events.
            return Array.Empty<DiscordRPC.Message.IMessage>();
        }

        public void SetPresence(RichPresence presence)
        {
        }

        public void Dispose()
        {
            IsInitialized = false;
        }

        // Keeps the compiler from warning that the event is never raised.
        internal void RaiseError(DiscordRPC.Message.ErrorMessage message)
        {
            OnError?.Invoke(this, message);
        }
    }
}

namespace DiscordRPC.Events
{
    public delegate void OnErrorEvent(object sender, DiscordRPC.Message.ErrorMessage e);
}

namespace DiscordRPC.IO
{
    public struct PipeFrame
    {
    }

    public interface INamedPipeClient : IDisposable
    {
        DiscordRPC.Logging.ILogger Logger { get; set; }

        bool IsConnected { get; }

        int ConnectedPipe { get; }

        bool Connect(int pipe);

        bool ReadFrame(out PipeFrame frame);

        bool WriteFrame(PipeFrame frame);

        void Close();
    }
}

namespace DiscordRPC.Logging
{
    public enum LogLevel
    {
        Trace = 1,
        Info = 2,
        Warning = 3,
        Error = 4,
        None = 256,
    }

    public interface ILogger
    {
        LogLevel Level { get; set; }

        void Trace(string message, params object[] args);

        void Info(string message, params object[] args);

        void Warning(string message, params object[] args);

        void Error(string message, params object[] args);
    }

    public class NullLogger : ILogger
    {
        public NullLogger()
        {
            Level = LogLevel.None;
        }

        public LogLevel Level { get; set; }

        public void Trace(string message, params object[] args)
        {
        }

        public void Info(string message, params object[] args)
        {
        }

        public void Warning(string message, params object[] args)
        {
        }

        public void Error(string message, params object[] args)
        {
        }
    }
}

namespace DiscordRPC.Message
{
    public abstract class IMessage
    {
    }

    public class ErrorMessage : IMessage
    {
        public string Message { get; set; }
    }
}
