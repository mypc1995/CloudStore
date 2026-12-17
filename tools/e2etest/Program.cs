using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Amazon.S3;
using CloudStore.Core;

namespace CloudStore.E2E;

/// <summary>
/// 端到端验证：上传 / 下载 / 删除三条链路对着本地假 S3 服务真跑一遍，
/// 重点核对两处容易算错的地方：
///   1) 删除时「成功数」必须等于 请求数 − 失败数；
///   2) 上传/下载的进度累计值必须等于实际字节数，且中途不能超过 100%。
/// </summary>
internal static class Program
{
    private const string HttpEndpoint = "http://127.0.0.1:9000";
    private const string TlsEndpoint = "https://127.0.0.1:9443";
    private const string Bucket = "demo";

    private static int _failures;
    private static int _checks;

    /// <summary>每次运行的唯一前缀：假服务的对象库是常驻的，键名带上它才不会互相干扰。</summary>
    private static readonly string RunId = DateTime.Now.ToString("HHmmss");

    /// <summary>当前套件名（http / tls），键名带上它，两套用例互不干扰。</summary>
    private static string _suite = "http";

    /// <summary>当前套件的端点，队列相关用例要用。</summary>
    private static string _endpoint = HttpEndpoint;

    private static string K(string name) => $"e2e/{_suite}/{name}";

    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        RunSuite("http", HttpEndpoint, tls: false);
        RunSuite("tls", TlsEndpoint, tls: true);

        Console.WriteLine();
        Console.WriteLine(_failures == 0
            ? $"全部通过：{_checks} 项断言。"
            : $"有 {_failures} 项断言未通过（共 {_checks} 项）。");

        return _failures == 0 ? 0 : 1;
    }

    /// <summary>跑一套完整用例。HTTP 与 HTTPS 各来一套，对照着看结果是否一致。</summary>
    private static void RunSuite(string label, string endpoint, bool tls)
    {
        Console.WriteLine();
        Console.WriteLine(new string('#', 66));
        Console.WriteLine($"# {label.ToUpperInvariant()} 套件：{endpoint}");
        Console.WriteLine(new string('#', 66));

        _suite = label;
        _endpoint = endpoint;
        StorageService? service = null;

        try
        {
            service = tls ? CreateTlsService(endpoint) : CreateService(endpoint);

            UploadSmall(service);
            UploadLargeMultipart(service);
            SameNameHandling(service);
            DownloadSingle(service);
            DownloadChunked(service);
            DeleteWithFailures(service);
            DeleteBatchFailureFallback(service);
            ServerSideCopy(service);
            TransferQueueFlow(service);
            TransferQueueFailure(service);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"\n未预期的异常：{ex}");
            _failures++;
        }
        finally
        {
            service?.Dispose();
        }
    }

    private static StorageSettings BuildSettings(string endpoint) => new()
    {
        Provider = StorageProvider.SelfHosted,
        CustomEndpoint = endpoint,
        AccessKeyId = "mockaccesskey",
        SecretAccessKey = "mocksecret",
        BucketName = Bucket,
        Addressing = S3Addressing.PathStyle,
        Region = "us-east-1",
        MaxConcurrency = 3,
        MultipartThresholdMb = 16,
        PartSizeMb = 8,
    };

    private static StorageService CreateService(string endpoint)
    {
        StorageSettings settings = BuildSettings(endpoint);
        StorageService service = StorageService.Create(settings, TimeSpan.FromMinutes(2));

        try
        {
            service.TestAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"连不上假 S3 服务（{endpoint}）：{ex.Message}");
            Console.WriteLine("请先运行：python tools\\mocks3\\mock_s3.py 9000");
            Environment.Exit(2);
        }

        Console.WriteLine("    连接方式：生产路径 StorageService.Create");
        return service;
    }

    /// <summary>
    /// HTTPS 套件：自签证书默认不被 SDK 信任。
    /// <para>
    /// 程序本身没有暴露「信任自定义 CA」的入口（ClientConfig 没有证书校验回调，
    /// ServicePointManager 的设置也不再影响 HttpClient），所以这里自己造 client，
    /// 注入一个只认「r2m-mocks3-local」这张证书的 HttpClientFactory；
    /// 其余配置项与 <see cref="StorageService.Create"/> 逐条一致，差别只有证书信任这一处。
    /// </para>
    /// </summary>
    private static StorageService CreateTlsService(string endpoint)
    {
        StorageSettings settings = BuildSettings(endpoint);

        var config = new AmazonS3Config
        {
            ServiceURL = settings.ResolveEndpoint(),
            AuthenticationRegion = settings.NormalizedRegion,
            UseHttp = false,
            ForcePathStyle = StorageProviders.ForcePathStyle(settings.Provider, settings),
            MaxErrorRetry = 5,
            Timeout = TimeSpan.FromMinutes(2),
            RequestChecksumCalculation = Amazon.Runtime.RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = Amazon.Runtime.ResponseChecksumValidation.WHEN_REQUIRED,
            HttpClientFactory = new PinnedCertHttpClientFactory(),
        };

        var client = new AmazonS3Client(settings.AccessKeyId.Trim(), settings.SecretAccessKey, config);
        Console.WriteLine("    连接方式：注入证书信任的 client（其余配置与生产一致）");
        return BuildService(client, settings);
    }

    /// <summary>用私有构造把外部造好的 client 塞进 StorageService。</summary>
    private static StorageService BuildService(AmazonS3Client client, StorageSettings settings)
    {
        var ctor = typeof(StorageService).GetConstructor(
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
            null,
            new[] { typeof(AmazonS3Client), typeof(StorageSettings) },
            null);

        if (ctor is null)
        {
            throw new InvalidOperationException("找不到 StorageService 的私有构造");
        }

        return (StorageService)ctor.Invoke(new object[] { client, settings });
    }

    /// <summary>只信任那张自签证书的 HTTP 客户端工厂。</summary>
    private sealed class PinnedCertHttpClientFactory : Amazon.Runtime.HttpClientFactory
    {
        public override HttpClient CreateHttpClient(Amazon.Runtime.IClientConfig clientConfig)
        {
            var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                    certificate is not null &&
                    certificate.Subject.Contains("r2m-mocks3-local", StringComparison.Ordinal),
            };

            return new HttpClient(handler, disposeHandler: true);
        }
    }

    // ---------------------------------------------------------------- 上传

    private static void UploadSmall(StorageService service)
    {
        Console.WriteLine("\n=== 1. 上传小文件（走单次 PUT）===");

        string path = TempFile("small.bin", 100 * 1024);
        string hash = FileHash(path);

        var tracker = new ProgressTracker();
        UploadResult result = MultipartUploader.UploadAsync(
            service, path, K("small.bin"), tracker.Report, CancellationToken.None,
            new UploadOptions(16L * 1024 * 1024, 8L * 1024 * 1024, 3, true, false)).GetAwaiter().GetResult();

        Check("键名未变", result.Key == K("small.bin"), result.Key);
        Check("未跳过", !result.Skipped, result.Skipped ? "跳过了" : "没有跳过");
        Check("进度累计 = 文件大小", tracker.Total == 100 * 1024, $"{tracker.Total} / {100 * 1024}");
        Check("进度中途未超 100%", tracker.Max <= 100 * 1024, $"峰值 {tracker.Max}");
        Check("进度单调不减", tracker.Monotonic, tracker.Monotonic ? "始终不减" : "出现了回退");

        // 直接读回来核对内容
        string remoteHash = ReadRemoteHash(service, K("small.bin"));
        Check("服务端内容一致", remoteHash == hash, $"{remoteHash} vs {hash}");

        long size = service.HeadAsync(K("small.bin"), CancellationToken.None).GetAwaiter().GetResult().ContentLength;
        Check("服务端大小一致", size == 100 * 1024, $"{size} / {100 * 1024}");
    }

    private static void UploadLargeMultipart(StorageService service)
    {
        Console.WriteLine("\n=== 2. 上传大文件（走分片上传，40MB / 5 片）===");

        const long size = 40L * 1024 * 1024;
        string path = TempFile("large.bin", (int)size);
        string hash = FileHash(path);

        var tracker = new ProgressTracker();
        UploadResult result = MultipartUploader.UploadAsync(
            service, path, K("large.bin"), tracker.Report, CancellationToken.None,
            new UploadOptions(16L * 1024 * 1024, 8L * 1024 * 1024, 4, true, false)).GetAwaiter().GetResult();

        Check("键名未变", result.Key == K("large.bin"), result.Key);
        Check("进度累计 = 文件大小", tracker.Total == size, $"{tracker.Total} / {size}");
        Check("进度中途未超 100%", tracker.Max <= size, $"峰值 {tracker.Max}");
        Check("进度单调不减", tracker.Monotonic, tracker.Monotonic ? "始终不减" : "出现了回退");

        long remoteSize = service.HeadAsync(K("large.bin"), CancellationToken.None).GetAwaiter().GetResult().ContentLength;
        Check("服务端大小一致", remoteSize == size, $"{remoteSize} / {size}");

        string remoteHash = ReadRemoteHash(service, K("large.bin"));
        Check("分片拼装后内容一致", remoteHash == hash, $"{remoteHash} vs {hash}");
    }

    private static void SameNameHandling(StorageService service)
    {
        Console.WriteLine("\n=== 3. 同名对象处理（跳过 / 自动改名）===");

        string path = TempFile("dup.bin", 4096);

        // 先正常传一次，把同名对象造出来
        MultipartUploader.UploadAsync(
            service, path, K($"{RunId}-dup.bin"), null, CancellationToken.None,
            new UploadOptions(16L * 1024 * 1024, 8L * 1024 * 1024, 3, true, false)).GetAwaiter().GetResult();

        UploadResult skipped = MultipartUploader.UploadAsync(
            service, path, K($"{RunId}-dup.bin"), null, CancellationToken.None,
            new UploadOptions(16L * 1024 * 1024, 8L * 1024 * 1024, 3, false, true)).GetAwaiter().GetResult();
        Check("同名且设为跳过 → 跳过", skipped.Skipped, skipped.Skipped ? "已跳过" : "没有跳过");

        UploadResult renamed = MultipartUploader.UploadAsync(
            service, path, K($"{RunId}-dup.bin"), null, CancellationToken.None,
            new UploadOptions(16L * 1024 * 1024, 8L * 1024 * 1024, 3, false, false)).GetAwaiter().GetResult();
        Check("同名且不覆盖 → 自动改名", renamed.Key == K($"{RunId}-dup (1).bin"), renamed.Key);
        Check("改名后未跳过", !renamed.Skipped, renamed.Skipped ? "跳过了" : "没有跳过");
    }

    // ---------------------------------------------------------------- 下载

    private static void DownloadSingle(StorageService service)
    {
        Console.WriteLine("\n=== 4. 下载小文件（单流）===");

        string target = Path.Combine(Path.GetTempPath(), "e2e-dl-small.bin");
        if (File.Exists(target))
        {
            File.Delete(target);
        }

        var tracker = new ProgressTracker();
        DownloadResult result = ParallelDownloader.DownloadAsync(
            service, K("small.bin"), target, tracker.Report, CancellationToken.None,
            new DownloadOptions(16L * 1024 * 1024, 8L * 1024 * 1024, 3)).GetAwaiter().GetResult();

        Check("下载大小一致", result.Size == 100 * 1024, result.Size.ToString());
        Check("下载进度累计 = 文件大小", tracker.Total == 100 * 1024, $"{tracker.Total} / {100 * 1024}");
        Check("下载进度中途未超 100%", tracker.Max <= 100 * 1024, $"峰值 {tracker.Max}");
        Check("下载进度单调不减", tracker.Monotonic, tracker.Monotonic ? "始终不减" : "出现了回退");
        Check("落盘内容一致", FileHash(target) == FileHash(TempFile("small.bin", 100 * 1024)), FileHash(target) == FileHash(TempFile("small.bin", 100 * 1024)) ? "哈希一致" : "哈希不一致");

        File.Delete(target);
    }

    private static void DownloadChunked(StorageService service)
    {
        Console.WriteLine("\n=== 5. 下载大文件（分块并发，Range 请求）===");

        string target = Path.Combine(Path.GetTempPath(), "e2e-dl-large.bin");
        if (File.Exists(target))
        {
            File.Delete(target);
        }

        var tracker = new ProgressTracker();
        DownloadResult result = ParallelDownloader.DownloadAsync(
            service, K("large.bin"), target, tracker.Report, CancellationToken.None,
            new DownloadOptions(16L * 1024 * 1024, 8L * 1024 * 1024, 4)).GetAwaiter().GetResult();

        const long size = 40L * 1024 * 1024;
        Check("下载大小一致", result.Size == size, result.Size.ToString());
        Check("下载进度累计 = 文件大小", tracker.Total == size, $"{tracker.Total} / {size}");
        Check("下载进度中途未超 100%", tracker.Max <= size, $"峰值 {tracker.Max}");
        Check("下载进度单调不减", tracker.Monotonic, tracker.Monotonic ? "始终不减" : "出现了回退");
        Check("落盘内容一致", FileHash(target) == FileHash(TempFile("large.bin", (int)size)), FileHash(target) == FileHash(TempFile("large.bin", (int)size)) ? "哈希一致" : "哈希不一致");

        File.Delete(target);
    }

    // ---------------------------------------------------------------- 删除

    private static void DeleteWithFailures(StorageService service)
    {
        Console.WriteLine("\n=== 6. 删除：一批里有失败的（计数必须扣掉失败项）===");

        var keys = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            keys.Add(K($"del-ok-{i}.txt"));
        }

        keys.Add(K("del-fail-delete-1.txt"));
        keys.Add(K("del-fail-delete-2.txt"));

        // 先把这 5 个对象造出来
        foreach (string key in keys)
        {
            PutSmall(service, key);
        }

        var progress = new SyncProgress();
        DeleteSummary summary = service.DeleteAsync(keys, progress, CancellationToken.None)
            .GetAwaiter().GetResult();

        Check("请求数 = 5", summary.Requested == 5, summary.Requested.ToString());
        Check("成功数 = 3（5 − 2 个失败）", summary.Deleted == 3, summary.Deleted.ToString());
        Check("失败数 = 2", summary.Errors.Count == 2, summary.Errors.Count.ToString());
        Check("失败清单指向正确的键",
            summary.Errors.Count == 2 &&
            summary.Errors.Any(e => e.Contains("fail-delete-1")) &&
            summary.Errors.Any(e => e.Contains("fail-delete-2")),
            string.Join(" | ", summary.Errors));
        Check("进度回调最大值 = 成功数", progress.Count > 0 && progress.Max == 3,
            progress.Count == 0 ? "(无回调)" : $"最大 {progress.Max}，共 {progress.Count} 次");

        // 真正删掉的应该查不到了，失败的还在
        Check("成功删除的对象已不存在", !Exists(service, K("del-ok-0.txt")), Exists(service, K("del-ok-0.txt")) ? "仍然存在" : "已删除");
        Check("失败的对象仍然存在", Exists(service, K("del-fail-delete-1.txt")), Exists(service, K("del-fail-delete-1.txt")) ? "还在" : "不见了");
    }

    private static void DeleteBatchFailureFallback(StorageService service)
    {
        Console.WriteLine("\n=== 7. 删除：整批请求失败 → 逐个重删兜底 ===");

        var keys = new List<string> { K("fb-ok-1.txt"), K("fb-ok-2.txt"), K("fb-fail-delete.txt") };

        foreach (string key in keys)
        {
            PutSmall(service, key);
        }

        // 让批量删除整体失败：键名里带 fail-batch
        var trigger = new List<string> { K("fb-ok-1.txt"), K("fb-ok-2.txt"), K("fail-batch-trigger.txt") };
        PutSmall(service, K("fail-batch-trigger.txt"));

        DeleteSummary summary = service.DeleteAsync(trigger, null, CancellationToken.None).GetAwaiter().GetResult();

        Check("整批失败后逐个重删 → 成功 3", summary.Deleted == 3, summary.Deleted.ToString());
        Check("失败计数 = 0", summary.Errors.Count == 0, summary.Errors.Count.ToString());

        DeleteSummary partial = service.DeleteAsync(keys, null, CancellationToken.None).GetAwaiter().GetResult();
        Check("逐个重删时仍按失败扣数（3 − 1）", partial.Deleted == 2, partial.Deleted.ToString());
        Check("逐个重删时失败计数 = 1", partial.Errors.Count == 1, partial.Errors.Count.ToString());
    }

    private static void ServerSideCopy(StorageService service)
    {
        Console.WriteLine("\n=== 8. 服务端复制（重命名走这条路）===");

        PutSmall(service, K("copy-src.txt"));

        bool copied = service.TryServerSideCopyAsync(K("copy-src.txt"), K("copy-dst.txt"), CancellationToken.None)
            .GetAwaiter().GetResult();

        Check("复制成功", copied, copied.ToString());
        Check("目标对象存在", Exists(service, K("copy-dst.txt")), Exists(service, K("copy-dst.txt")) ? "存在" : "不存在");
        Check("源对象仍在（复制不删源）", Exists(service, K("copy-src.txt")), Exists(service, K("copy-src.txt")) ? "还在" : "不见了");

        string src = ReadRemoteHash(service, K("copy-src.txt"));
        string dst = ReadRemoteHash(service, K("copy-dst.txt"));
        Check("复制后内容一致", src == dst, $"{src} vs {dst}");
    }

    // ---------------------------------------------------------------- 队列

    private static void TransferQueueFlow(StorageService service)
    {
        Console.WriteLine("\n=== 9. 走传输队列（界面上的上传 / 下载任务就是这条链路）===");

        string path = TempFile("queue.bin", 2 * 1024 * 1024);
        var info = new FileInfo(path);
        StorageSettings settings = QueueSettings();

        TransferItem upload = TransferQueue.CreateUpload(service, settings, path, K($"{RunId}-queue.bin"), info.Length);
        TransferManager.Instance.MaxConcurrency = 3;
        TransferManager.Instance.Add(upload);
        WaitFor(upload);

        Check("上传任务终态 = 已完成", upload.State == TransferState.Completed, upload.State.ToString());
        Check("上传任务无错误", string.IsNullOrEmpty(upload.Error), upload.Error ?? "（无）");
        Check("上传任务进度 = 文件大小", upload.Transferred == info.Length, $"{upload.Transferred} / {info.Length}");
        Check("上传任务百分比 = 100", upload.Percent == 100, upload.Percent.ToString());
        Check("上传任务结果文本为空", upload.Result is null, upload.Result ?? "（无）");

        string target = Path.Combine(Path.GetTempPath(), "e2e-queue-dl.bin");
        if (File.Exists(target))
        {
            File.Delete(target);
        }

        TransferItem download = TransferQueue.CreateDownload(service, settings, K($"{RunId}-queue.bin"), target, info.Length);
        TransferManager.Instance.Add(download);
        WaitFor(download);

        Check("下载任务终态 = 已完成", download.State == TransferState.Completed, download.State.ToString());
        Check("下载任务无错误", string.IsNullOrEmpty(download.Error), download.Error ?? "（无）");
        Check("下载任务进度 = 文件大小", download.Transferred == info.Length, $"{download.Transferred} / {info.Length}");
        string dlHash = FileHash(target);
        string srcHash = FileHash(path);
        Check("下载落盘内容一致", dlHash == srcHash, $"{dlHash} vs {srcHash}（落盘 {new FileInfo(target).Length} 字节）");

        File.Delete(target);
    }

    private static void TransferQueueFailure(StorageService service)
    {
        Console.WriteLine("\n=== 10. 走传输队列上传失败（假服务注入 500）===");

        string path = TempFile("queue-fail.bin", 64 * 1024);
        var info = new FileInfo(path);

        TransferItem item = TransferQueue.CreateUpload(
            service, QueueSettings(), path, K("fail-upload-queue.bin"), info.Length);
        TransferManager.Instance.Add(item);
        WaitFor(item);

        Check("失败任务终态 = 失败", item.State == TransferState.Failed, item.State.ToString());
        Check("失败任务带错误信息", !string.IsNullOrEmpty(item.Error), item.Error ?? "（无）");
        Check("错误信息里能看到服务端的错", item.Error?.Contains("Injected upload failure") == true,
            item.Error?.Replace("\r\n", " ") ?? "（无）");
    }

    private static StorageSettings QueueSettings() => new()
    {
        Provider = StorageProvider.SelfHosted,
        CustomEndpoint = _endpoint,
        AccessKeyId = "mockaccesskey",
        SecretAccessKey = "mocksecret",
        BucketName = Bucket,
        Addressing = S3Addressing.PathStyle,
        Region = "us-east-1",
        MaxConcurrency = 3,
        MultipartThresholdMb = 16,
        PartSizeMb = 8,
    };

    private static void WaitFor(TransferItem item)
    {
        var sw = Stopwatch.StartNew();

        while (item.State is TransferState.Waiting or TransferState.Running && sw.Elapsed < TimeSpan.FromMinutes(3))
        {
            Thread.Sleep(50);
        }
    }

    // ---------------------------------------------------------------- 工具

    private static void PutSmall(StorageService service, string key)
    {
        string path = TempFile("put-" + Guid.NewGuid().ToString("N")[..8] + ".txt", 2048);
        MultipartUploader.UploadAsync(service, path, key, null, CancellationToken.None,
            new UploadOptions(16L * 1024 * 1024, 8L * 1024 * 1024, 3, true, false))
            .GetAwaiter().GetResult();
        File.Delete(path);
    }

    private static bool Exists(StorageService service, string key)
    {
        try
        {
            service.HeadAsync(key, CancellationToken.None).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception ex) when (ErrorInfo.IsNotFound(ex))
        {
            return false;
        }
    }

    private static string ReadRemoteHash(StorageService service, string key)
    {
        using ObjectStream remote = service.OpenAsync(key, null, null, CancellationToken.None).GetAwaiter().GetResult();
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(remote.Body));
    }

    private static string TempFile(string name, int size)
    {
        string path = Path.Combine(Path.GetTempPath(), "e2e-" + name);

        if (File.Exists(path) && new FileInfo(path).Length == size)
        {
            return path;
        }

        var data = new byte[size];

        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i * 31 + 7);
        }

        File.WriteAllBytes(path, data);
        return path;
    }

    private static string FileHash(string path)
    {
        using var sha = SHA256.Create();
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(stream));
    }

    private static void Check(string name, bool ok, string actual)
    {
        _checks++;
        if (!ok)
        {
            _failures++;
        }

        Console.WriteLine($"  {(ok ? "✓" : "✗")} {name}：{actual}");
    }

    /// <summary>
    /// 同步记录进度回调。
    /// 不用 Progress&lt;T&gt;：它会把回调丢到 SynchronizationContext / 线程池，
    /// 控制台里是异步触发的，断言时可能还没跑到，会造成「无回调」这种假通过。
    /// </summary>
    private sealed class SyncProgress : IProgress<int>
    {
        private readonly List<int> _values = new();

        public int Count => _values.Count;

        public int Max => _values.Count == 0 ? 0 : _values.Max();

        public void Report(int value) => _values.Add(value);
    }

    /// <summary>记录进度回调的累计值、峰值与单调性。</summary>
    private sealed class ProgressTracker
    {
        private readonly object _sync = new();
        private long _total;
        private long _max;

        public long Total
        {
            get
            {
                lock (_sync)
                {
                    return _total;
                }
            }
        }

        public long Max
        {
            get
            {
                lock (_sync)
                {
                    return _max;
                }
            }
        }

        public bool Monotonic { get; private set; } = true;

        public void Report(long bytes)
        {
            lock (_sync)
            {
                long before = _total;
                _total += bytes;

                if (_total < before)
                {
                    Monotonic = false;
                }

                if (_total > _max)
                {
                    _max = _total;
                }
            }
        }
    }
}
