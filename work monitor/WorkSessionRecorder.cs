using System;
using System.IO;
using System.Security;

namespace work_monitor
{
    /// <summary>
    /// Turns activity state transitions into "started working" / "stopped working" records.
    /// A session starts on the first activity after an idle period and ends when the monitor
    /// reaches <see cref="WorkState.NotWorking"/>; the recorded stop time is the time of the
    /// last detected activity, not the moment the timeout expired.
    /// </summary>
    public sealed class WorkSessionRecorder : IDisposable
    {
        private readonly MouseActivityMonitor _monitor;
        private readonly object _gate = new();

        private DateTimeOffset? _sessionStart;
        private string? _sessionNote;
        private string? _pendingNote;
        private bool _disposed;

        /// <summary>Raised after a session starts, ends or fails to save. Invoked on the monitor thread.</summary>
        public event EventHandler? HistoryChanged;

        /// <summary>Raised when the note of the running session changes.</summary>
        public event EventHandler? CurrentSessionNoteChanged;

        public WorkSessionRecorder(MouseActivityMonitor monitor)
        {
            _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
            _monitor.StateChanged += Monitor_StateChanged;
            _monitor.ActivityDetected += Monitor_ActivityDetected;
        }

        /// <summary>Start of the session that is still running, or <c>null</c> when idle.</summary>
        public DateTimeOffset? CurrentSessionStart
        {
            get
            {
                lock (_gate)
                {
                    return _sessionStart;
                }
            }
        }

        /// <summary>Note for the session that is still running, or <c>null</c> when idle.</summary>
        public string? CurrentSessionNote
        {
            get
            {
                lock (_gate)
                {
                    return _sessionNote;
                }
            }
            set
            {
                string? note = NormalizeNote(value);
                bool changed;

                lock (_gate)
                {
                    changed = !string.Equals(_sessionNote, note, StringComparison.Ordinal);
                    if (!changed)
                    {
                        return;
                    }

                    _sessionNote = note;
                }

                CurrentSessionNoteChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Note waiting for a manually started session. It is used when a new session is
        /// requested while the monitor is not working: the session starts on the first real
        /// activity instead, so idle time is never counted.
        /// </summary>
        public string? PendingSessionNote
        {
            get
            {
                lock (_gate)
                {
                    return _pendingNote;
                }
            }
        }

        /// <summary>Message of the last failed history write, or <c>null</c> when all writes succeeded.</summary>
        public string? LastError { get; private set; }

        private static string? NormalizeNote(string? note)
        {
            return string.IsNullOrWhiteSpace(note) ? null : note;
        }

        /// <summary>
        /// Saves the session that is still running at its last activity time. Called when the
        /// application closes so work done since the session started is not lost.
        /// </summary>
        public void Flush()
        {
            bool noteCleared = false;

            lock (_gate)
            {
                if (_sessionStart is { } start)
                {
                    _sessionStart = null;

                    Write(start, ToLocal(_monitor.LastActivityUtc), _sessionNote);
                    noteCleared = _sessionNote is not null;
                    _sessionNote = null;
                }
            }

            if (noteCleared)
            {
                CurrentSessionNoteChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Finishes the running session at the current time and starts a new one with a label,
        /// so a change of task is visible in the history as two separate sessions. If the
        /// monitor is not working, the label is held until the first activity and the session
        /// starts then, so idle time is never counted.
        /// </summary>
        public void StartNewSession(string? note)
        {
            DateTimeOffset now = DateTimeOffset.Now;
            bool historyChanged = false;

            lock (_gate)
            {
                if (_sessionStart is { } start)
                {
                    // End at the last detected activity, as automatic stops do, so a pause
                    // before the click is not counted as work.
                    DateTimeOffset stop = ToLocal(_monitor.LastActivityUtc);
                    Write(start, stop <= start ? now : stop, _sessionNote);
                    _sessionStart = null;
                    _sessionNote = null;
                    historyChanged = true;
                }

                if (_monitor.State == WorkState.Working)
                {
                    _sessionStart = now;
                    _sessionNote = NormalizeNote(note);
                    _pendingNote = null;
                    historyChanged = true;
                }
                else
                {
                    _sessionNote = null;
                    _pendingNote = NormalizeNote(note);
                }
            }

            if (historyChanged)
            {
                HistoryChanged?.Invoke(this, EventArgs.Empty);
            }

            CurrentSessionNoteChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Finishes the running session at the current time without starting another one.</summary>
        public void EndSession()
        {
            bool historyChanged = false;

            lock (_gate)
            {
                if (_sessionStart is { } start)
                {
                    DateTimeOffset stop = ToLocal(_monitor.LastActivityUtc);
                    Write(start, stop <= start ? DateTimeOffset.Now : stop, _sessionNote);
                    _sessionStart = null;
                    _sessionNote = null;
                    _pendingNote = null;
                    historyChanged = true;
                }
            }

            if (historyChanged)
            {
                HistoryChanged?.Invoke(this, EventArgs.Empty);
                CurrentSessionNoteChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Starts a session on the first input, even when the monitor was already
        /// <see cref="WorkState.Working"/> (for example right after the application starts), so
        /// a continuously active user still gets a history record.
        /// </summary>
        private void Monitor_ActivityDetected(object? sender, EventArgs e)
        {
            bool started = false;
            bool noteCleared = false;

            lock (_gate)
            {
                if (_sessionStart is null)
                {
                    string? previousNote = _sessionNote;
                    _sessionStart = ToLocal(_monitor.LastActivityUtc);
                    _sessionNote = _pendingNote;
                    _pendingNote = null;
                    noteCleared = !string.Equals(previousNote, _sessionNote, StringComparison.Ordinal);
                    started = true;
                }
            }

            if (started)
            {
                HistoryChanged?.Invoke(this, EventArgs.Empty);
                if (noteCleared)
                {
                    CurrentSessionNoteChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        private void Monitor_StateChanged(object? sender, WorkStateChangedEventArgs e)
        {
            bool changed = false;
            bool noteChanged = false;

            lock (_gate)
            {
                switch (e.State)
                {
                    case WorkState.Working:
                        if (_sessionStart is null)
                        {
                            string? previousNote = _sessionNote;
                            _sessionStart = ToLocal(e.LastActivityUtc);
                            _sessionNote = _pendingNote;
                            _pendingNote = null;
                            noteChanged = !string.Equals(previousNote, _sessionNote, StringComparison.Ordinal);
                            changed = true;
                        }

                        break;

                    case WorkState.NotWorking:
                        if (_sessionStart is { } start)
                        {
                            _sessionStart = null;

                            // Use the monitor's timestamp: while activity is continuous no state
                            // transitions are raised, so the event's timestamp can be older than
                            // the actual last activity.
                            Write(start, ToLocal(_monitor.LastActivityUtc), _sessionNote);
                            noteChanged = _sessionNote is not null;
                            _sessionNote = null;
                            changed = true;
                        }

                        break;
                }
            }

            if (changed)
            {
                HistoryChanged?.Invoke(this, EventArgs.Empty);
                if (noteChanged)
                {
                    CurrentSessionNoteChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        private void Write(DateTimeOffset start, DateTimeOffset stop, string? note)
        {
            if (stop <= start)
            {
                return;
            }

            try
            {
                HistoryStore.Append(start, stop, note);
                LastError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or SecurityException)
            {
                LastError = $"The work history could not be saved: {ex.Message}";
            }
        }

        private static DateTimeOffset ToLocal(DateTime utc)
        {
            DateTime unspecified = DateTime.SpecifyKind(utc, DateTimeKind.Utc);

            return new DateTimeOffset(unspecified).ToLocalTime();
        }

        /// <summary>
        /// If the last completed record ended within the idle timeout, resume it as the
        /// active session instead of starting a new one. A locked workstation never resumes
        /// a session. Called at application startup.
        /// </summary>
        public void ResumeLastSessionIfNeeded()
        {
            bool changed = false;
            bool noteRestored = false;

            lock (_gate)
            {
                if (_sessionStart is not null)
                {
                    return;
                }

                WorkRecord? last = HistoryStore.GetLastCompletedRecord();
                if (last is null || !last.Stop.HasValue)
                {
                    return;
                }

                // A locked workstation is not a running session, even within the timeout, so
                // the record stays completed and a fresh session starts after unlocking.
                if (_monitor.IsWorkstationLocked || DateTimeOffset.Now - last.Stop.Value >= _monitor.IdleTimeout)
                {
                    return;
                }

                HistoryStore.RemoveCompletedRecord(last.Start, last.Stop.Value);
                _sessionStart = last.Start;
                _sessionNote = NormalizeNote(last.Note);
                _pendingNote = null;
                noteRestored = _sessionNote is not null;
                changed = true;
            }

            if (changed)
            {
                HistoryChanged?.Invoke(this, EventArgs.Empty);
                if (noteRestored)
                {
                    CurrentSessionNoteChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _monitor.StateChanged -= Monitor_StateChanged;
            _monitor.ActivityDetected -= Monitor_ActivityDetected;

            Flush();
        }
    }
}
