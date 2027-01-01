using System;
using System.Collections.Concurrent;
using System.Threading;
using EasyCdMp3.Core;

namespace EasyCdMp3.Windows
{
    public sealed class JobRunnerBridge : IProgressSink, IDisposable
    {
        private readonly ConcurrentQueue<JobProgressEvent> _eventQueue = new ConcurrentQueue<JobProgressEvent>();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly object _stateLock = new object();

        private volatile bool _isStarted;
        private volatile bool _isFinished;
        private volatile bool _isCancelled;
        private volatile bool _isFaulted;
        private volatile bool _isCancelRequested;
        private int _disposedFlag;

        private object _result;
        private AppErrorCode _errorCode = AppErrorCode.None;
        private string _errorMessage = string.Empty;
        private string _technicalDetail = string.Empty;

        public CancellationToken Token
        {
            get { return _cts.Token; }
        }

        public bool IsStarted
        {
            get { return _isStarted; }
        }

        public bool IsFinished
        {
            get { return _isFinished; }
        }

        public bool IsCancelled
        {
            get { return _isCancelled; }
        }

        public bool IsFaulted
        {
            get { return _isFaulted; }
        }

        public bool IsCancelRequested
        {
            get { return _isCancelRequested; }
        }

        public object Result
        {
            get
            {
                lock (_stateLock)
                {
                    return _result;
                }
            }
        }

        public AppErrorCode ErrorCode
        {
            get
            {
                lock (_stateLock)
                {
                    return _errorCode;
                }
            }
        }

        public string ErrorMessage
        {
            get
            {
                lock (_stateLock)
                {
                    return _errorMessage;
                }
            }
        }

        public string TechnicalDetail
        {
            get
            {
                lock (_stateLock)
                {
                    return _technicalDetail;
                }
            }
        }

        public void MarkStarted()
        {
            _isStarted = true;
        }

        // UI スレッドからロックフリーで即時復帰するキャンセル要求
        public void RequestCancel()
        {
            _isCancelRequested = true;
            if (Volatile.Read(ref _disposedFlag) != 0)
            {
                return;
            }

            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Report(JobProgressEvent progressEvent)
        {
            if (progressEvent != null)
            {
                _eventQueue.Enqueue(progressEvent);
            }
        }

        public void EnqueueEvent(JobProgressEvent progressEvent)
        {
            Report(progressEvent);
        }

        public bool TryDequeueEvent(out JobProgressEvent progressEvent)
        {
            return _eventQueue.TryDequeue(out progressEvent);
        }

        public void Complete(object result)
        {
            lock (_stateLock)
            {
                _result = result;
                _errorCode = AppErrorCode.None;
                _errorMessage = string.Empty;
                _technicalDetail = string.Empty;
            }
            _isCancelled = false;
            _isFaulted = false;
            _isFinished = true;
        }

        public void MarkCancelled(string userMessage)
        {
            lock (_stateLock)
            {
                _errorCode = AppErrorCode.Cancelled;
                _errorMessage = string.IsNullOrEmpty(userMessage)
                    ? ErrorCatalog.FormatUserMessage(AppErrorCode.Cancelled)
                    : userMessage;
                _technicalDetail = string.Empty;
            }
            _isCancelled = true;
            _isFaulted = false;
            _isFinished = true;
        }

        public void Fail(AppErrorCode errorCode, string userMessage, string technicalDetail)
        {
            lock (_stateLock)
            {
                _errorCode = errorCode;
                _errorMessage = string.IsNullOrEmpty(userMessage)
                    ? ErrorCatalog.FormatUserMessage(errorCode)
                    : userMessage;
                _technicalDetail = technicalDetail ?? string.Empty;
            }
            _isCancelled = false;
            _isFaulted = true;
            _isFinished = true;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposedFlag, 1) == 0)
            {
                _cts.Dispose();
            }
        }
    }
}
