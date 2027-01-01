// Copyright (c) RazorConsole. All rights reserved.

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace RazorConsole.Cli.Dev;

/// <summary>
/// The process's terminal in raw mode: every key, Ctrl+C included, arrives as input. Disposing it restores the terminal.
/// </summary>
internal sealed partial class RawConsole : IRawTerminal, IDisposable
{
    // How long one blocking wait takes at most, so that a cancelled read ends soon.
    private const int WaitMilliseconds = 50;

    private readonly Stream _output = Console.OpenStandardOutput();
    private readonly IRawInput _input = OperatingSystem.IsWindows() ? new WindowsInput() : new UnixInput();

    private interface IRawInput : IDisposable
    {
        /// <summary>
        /// Waits for input: empty when there is none yet, <see langword="null"/> when there will be no more.
        /// </summary>
        string? Read(int milliseconds);
    }

    public (int Width, int Height) Size => (Math.Max(1, Console.WindowWidth), Math.Max(1, Console.WindowHeight));

    public Task<string?> ReadAsync(TimeSpan timeout, CancellationToken cancellationToken)
        => Task.Run(
            string? () =>
            {
                var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var left = deadline - Environment.TickCount64;
                    var text = _input.Read((int)Math.Clamp(left, 0, WaitMilliseconds));
                    if (text is not "" || left <= 0)
                    {
                        return text;
                    }
                }
            },
            cancellationToken);

    public void Write(string text)
    {
        _output.Write(Encoding.UTF8.GetBytes(text));
        _output.Flush();
    }

    public void Dispose() => _input.Dispose();

    [UnsupportedOSPlatform("windows")]
    private sealed unsafe partial class UnixInput : IRawInput
    {
        private const int StandardInput = 0;
        private const int Now = 0;
        private const short CanRead = 1;

        // termios is opaque here and smaller than this on every platform.
        private readonly byte[] _original = new byte[256];
        private readonly byte[] _bytes = new byte[4096];
        private readonly Decoder _utf8 = Encoding.UTF8.GetDecoder();

        public UnixInput()
        {
            fixed (byte* original = _original)
            {
                if (tcgetattr(StandardInput, original) != 0)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
            }

            fixed (byte* raw = (byte[])_original.Clone())
            {
                cfmakeraw(raw);
                if (tcsetattr(StandardInput, Now, raw) != 0)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
            }

            AppDomain.CurrentDomain.ProcessExit += OnExit;
        }

        public string? Read(int milliseconds)
        {
            var descriptor = new PollDescriptor { Descriptor = StandardInput, Events = CanRead };
            if (poll(&descriptor, 1, milliseconds) <= 0)
            {
                return string.Empty;
            }

            nint count;
            fixed (byte* bytes = _bytes)
            {
                count = read(StandardInput, bytes, (nuint)_bytes.Length);
            }

            if (count <= 0)
            {
                return null;
            }

            var text = new char[_utf8.GetCharCount(_bytes, 0, (int)count)];
            _utf8.GetChars(_bytes, 0, (int)count, text, 0);
            return new string(text);
        }

        public void Dispose()
        {
            AppDomain.CurrentDomain.ProcessExit -= OnExit;
            fixed (byte* original = _original)
            {
                _ = tcsetattr(StandardInput, Now, original);
            }
        }

        private void OnExit(object? sender, EventArgs e) => Dispose();

        [StructLayout(LayoutKind.Sequential)]
        private struct PollDescriptor
        {
            public int Descriptor;
            public short Events;
            public short ReturnedEvents;
        }

        [LibraryImport("libc", SetLastError = true)]
        private static partial int tcgetattr(int fd, byte* state);

        [LibraryImport("libc", SetLastError = true)]
        private static partial int tcsetattr(int fd, int action, byte* state);

        [LibraryImport("libc")]
        private static partial void cfmakeraw(byte* state);

        [LibraryImport("libc")]
        private static partial int poll(PollDescriptor* descriptors, nuint count, int timeout);

        [LibraryImport("libc")]
        private static partial nint read(int fd, byte* buffer, nuint count);
    }

    [SupportedOSPlatform("windows")]
    private sealed unsafe partial class WindowsInput : IRawInput
    {
        private const int StandardInput = -10;
        private const int StandardOutput = -11;
        private const ushort KeyEvent = 1;
        private const ushort AltKey = 0x12;

        // Processed, line and echo input, mouse records and quick edit.
        private const uint CookedInput = 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0040;
        private const uint ExtendedFlags = 0x0080;
        private const uint VirtualTerminalInput = 0x0200;
        private const uint ProcessedOutput = 0x0001;
        private const uint VirtualTerminalProcessing = 0x0004;
        private const uint DisableNewlineAutoReturn = 0x0008;

        private readonly nint _input = GetStdHandle(StandardInput);
        private readonly nint _output = GetStdHandle(StandardOutput);
        private readonly uint _inputMode;
        private readonly uint _outputMode;

        public WindowsInput()
        {
            uint inputMode;
            uint outputMode;
            if (GetConsoleMode(_input, &inputMode) == 0
                || GetConsoleMode(_output, &outputMode) == 0
                || SetConsoleMode(_input, (inputMode & ~CookedInput) | ExtendedFlags | VirtualTerminalInput) == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            _inputMode = inputMode;
            _outputMode = outputMode;
            _ = SetConsoleMode(_output, outputMode | ProcessedOutput | VirtualTerminalProcessing | DisableNewlineAutoReturn);
        }

        public string? Read(int milliseconds)
        {
            if (WaitForSingleObject(_input, (uint)milliseconds) != 0)
            {
                return string.Empty;
            }

            const int Count = 128;
            var records = stackalloc InputRecord[Count];
            uint read;
            if (ReadConsoleInputW(_input, records, Count, &read) == 0)
            {
                return null;
            }

            var text = new StringBuilder();
            for (var i = 0; i < read; i++)
            {
                // The console turns keys, mouse events and pastes into terminal input, one character per key record. A
                // character composed with Alt and the number pad comes with the release of Alt.
                var record = records[i];
                if (record.Type == KeyEvent && record.Character != 0 && (record.KeyDown != 0 || record.VirtualKey == AltKey))
                {
                    text.Append((char)record.Character, Math.Max((ushort)1, record.Repeat));
                }
            }

            return text.ToString();
        }

        public void Dispose()
        {
            _ = SetConsoleMode(_input, _inputMode | ExtendedFlags);
            _ = SetConsoleMode(_output, _outputMode);
        }

        [StructLayout(LayoutKind.Explicit, Size = 20)]
        private struct InputRecord
        {
            [FieldOffset(0)]
            public ushort Type;

            [FieldOffset(4)]
            public int KeyDown;

            [FieldOffset(8)]
            public ushort Repeat;

            [FieldOffset(10)]
            public ushort VirtualKey;

            [FieldOffset(14)]
            public ushort Character;
        }

        [LibraryImport("kernel32.dll")]
        private static partial nint GetStdHandle(int handle);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial int GetConsoleMode(nint handle, uint* mode);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial int SetConsoleMode(nint handle, uint mode);

        [LibraryImport("kernel32.dll")]
        private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial int ReadConsoleInputW(nint handle, InputRecord* records, uint length, uint* read);
    }
}
