using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace StrataTheme.Controls;

internal readonly record struct MarkdownImageSource(
    string CacheKey,
    string DisplayTarget,
    Uri? RemoteUri,
    string? LocalPath);

internal readonly record struct MarkdownImageDownload(
    byte[] Content,
    string ContentType);

public partial class StrataMarkdown
{
    /// <summary>
    /// Optional absolute directory for document-relative images. Null preserves chat image resolution.
    /// </summary>
    public static readonly StyledProperty<string?> ImageBaseDirectoryProperty =
        AvaloniaProperty.Register<StrataMarkdown, string?>(nameof(ImageBaseDirectory),
            validate: directory => directory is null || Path.IsPathFullyQualified(directory));

    public string? ImageBaseDirectory
    {
        get => GetValue(ImageBaseDirectoryProperty);
        set => SetValue(ImageBaseDirectoryProperty, value);
    }

    private const long MaxMarkdownImageBytes = 20 * 1024 * 1024;
    private const double MaxMarkdownImageWidth = 640;
    private const double MaxMarkdownImageHeight = 480;
    private const double MaxInlineMarkdownImageWidth = 240;
    private const double MaxInlineMarkdownImageHeight = 180;
    private const int MaxMarkdownImageRedirects = 4;
    private const int MaxConcurrentMarkdownImagesPerComponent = 2;
    private const int MaxConcurrentMarkdownImagesPerHost = 2;
    private const int MaxRemoteMarkdownImageAttempts = 2;
    private static readonly TimeSpan MarkdownImageRequestTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MarkdownImageRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MarkdownImageDefaultRateLimitCooldown = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MarkdownImageFailureCacheDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MarkdownImageMaxDelaySlice = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MarkdownImageRequestSpacing = TimeSpan.FromMilliseconds(500);
    private static readonly HttpClient MarkdownImageHttpClient = CreateMarkdownImageHttpClient();
    private static readonly ConcurrentDictionary<string, MarkdownImageHostLimiter> MarkdownImageHostLimiters =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly SemaphoreSlim _imageDownloadGate =
        new(MaxConcurrentMarkdownImagesPerComponent, MaxConcurrentMarkdownImagesPerComponent);
    private readonly Dictionary<string, MarkdownImageCacheEntry> _imageCache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _imageKeysUsed = new(StringComparer.Ordinal);
    private MarkdownImageViewer? _expandedImageViewer;

    private Inline CreateImageInline(string altText, string imageTarget, double fontSize)
    {
        var frame = CreateMarkdownImageFrame(
            altText,
            imageTarget,
            fontSize,
            MaxInlineMarkdownImageWidth,
            MaxInlineMarkdownImageHeight);
        return frame is null
            ? CreateImageFallbackInline(altText, fontSize)
            : new InlineUIContainer(frame);
    }

    private Control CreateImageBlockControl(string altText, string imageTarget)
    {
        var frame = CreateMarkdownImageFrame(
            altText,
            imageTarget,
            _bodyFontSize,
            MaxMarkdownImageWidth,
            MaxMarkdownImageHeight);
        if (frame is not null)
            return frame;

        var placeholder = new TextBlock
        {
            Text = UiLabels.Format("imageFallback", string.IsNullOrWhiteSpace(altText) ? UiLabels["imageUnavailable"] : altText),
            FontSize = _bodyFontSize,
            FontStyle = FontStyle.Italic,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 10),
        };
        placeholder.Classes.Add("strata-md-image-placeholder");

        var fallback = new MarkdownBorder
        {
            Name = "MarkdownImage",
            Child = placeholder,
            MinWidth = 80,
            MinHeight = 56,
            MaxWidth = MaxMarkdownImageWidth,
            HorizontalAlignment = HorizontalAlignment.Left,
            Styles = { new ImageFrameStyles() },
        };
        fallback.Classes.Add("strata-md-image");
        return fallback;
    }

    private Border? CreateMarkdownImageFrame(
        string altText,
        string imageTarget,
        double fontSize,
        double maxWidth,
        double maxHeight)
    {
        if (!TryResolveMarkdownImageSource(imageTarget, out var source, ImageBaseDirectory))
            return null;

        _imageKeysUsed.Add(source.CacheKey);
        MarkdownImageCacheEntry? cacheEntry = null;
        if (_imageCache.TryGetValue(source.CacheKey, out var existingEntry))
        {
            if (existingEntry.IsRetryReady)
            {
                existingEntry.Dispose();
                _imageCache.Remove(source.CacheKey);
            }
            else
            {
                cacheEntry = existingEntry;
            }
        }

        if (cacheEntry is null)
        {
            cacheEntry = new MarkdownImageCacheEntry(source, LoadMarkdownImageForControlAsync);
            _imageCache[source.CacheKey] = cacheEntry;
        }

        var label = GetMarkdownImageLabel(altText, source);
        var image = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = maxWidth,
            MaxHeight = maxHeight,
            IsVisible = false,
            Opacity = 0,
        };
        image.Classes.Add("strata-md-image-content");

        var placeholder = new TextBlock
        {
            Text = label,
            FontSize = fontSize,
            FontStyle = FontStyle.Italic,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 10, 12, 6),
        };
        placeholder.Classes.Add("strata-md-image-placeholder");

        var progress = CreateImageProgress();
        var loadingContent = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        loadingContent.Children.Add(placeholder);
        loadingContent.Children.Add(progress);

        var content = new Grid();
        content.Children.Add(image);
        content.Children.Add(loadingContent);

        var expandButton = CreateImageFrameAction(
            "MarkdownImageExpand",
            StrataIcons.Expand,
            UiLabels["imageFullScreen"]);
        expandButton.IsVisible = false;
        AutomationProperties.SetHelpText(expandButton, label);

        // On a desktop the picture's quick actions rise in its corner while the pointer is over it; a
        // phone has no hover, so there the whole picture is the way into the viewer.
        var actions = new StackPanel
        {
            Name = "MarkdownImageActions",
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            IsVisible = !IsTouchFirstPlatform,
        };
        actions.Classes.Add("strata-md-image-actions");
        var host = ImageActionHost;
        var revealButton = source.LocalPath is not null && OffersImageFileLocation(host)
            ? CreateImageFrameAction("MarkdownImageReveal", StrataIcons.Folder, UiLabels["imageShowInFolder"])
            : null;
        var copyButton = CanCopyMarkdownImage(host)
            ? CreateImageFrameAction("MarkdownImageCopy", StrataIcons.Copy, UiLabels["imageCopy"])
            : null;
        foreach (var button in new[] { revealButton, copyButton })
        {
            if (button is null)
                continue;
            button.IsVisible = false;
            actions.Children.Add(button);
        }
        actions.Children.Add(expandButton);
        content.Children.Add(actions);

        var frame = new MarkdownBorder
        {
            Name = "MarkdownImage",
            Child = content,
            MinWidth = 80,
            MinHeight = 56,
            MaxWidth = maxWidth,
            MaxHeight = maxHeight,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Styles = { new ImageFrameStyles() },
        };
        frame.Classes.Add("strata-md-image");
        AutomationProperties.SetName(frame, label);
        AutomationProperties.SetHelpText(frame, UiLabels.Format("imageLoadingFrom", source.DisplayTarget));
        ToolTip.SetTip(frame, source.DisplayTarget);
        frame.SetValue(ImageFrameInfoProperty, new MarkdownImageFrameInfo(source, label, image));
        expandButton.Click += (_, _) => OpenMarkdownImageViewer(frame);
        if (revealButton is not null)
            revealButton.Click += (_, _) => RunFrameImageAction(frame, MarkdownImageAction.Reveal);
        if (copyButton is not null)
            copyButton.Click += (_, _) => RunFrameImageAction(frame, MarkdownImageAction.Copy);
        // A click or tap on the picture opens it. Text around an inline picture takes the pointer for
        // selection, so the press is seen even when handled and the release is caught by the markdown.
        frame.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (image.Source is null)
                return;
            var buttons = e.GetCurrentPoint(frame).Properties;
            if (buttons.IsRightButtonPressed && !IsTouchFirstPlatform)
            {
                // Otherwise the surrounding selectable text captures the release and gets the menu.
                e.Handled = true;
                return;
            }
            if (!buttons.IsLeftButtonPressed || IsInsideButton(e.Source as Visual, frame))
                return;
            _pressedImage = (frame, e.Pointer, e.GetPosition(frame));
            EnsureImageReleaseHandler();
        }, handledEventsToo: true);
        frame.ContextRequested += (_, e) =>
        {
            if (!HasImageMenu(frame))
                return;
            e.Handled = true;
            ShowMarkdownImageMenu(frame);
        };

        _ = PopulateMarkdownImageAsync(
            cacheEntry,
            frame,
            image,
            loadingContent,
            progress,
            placeholder,
            actions,
            label);
        return frame;
    }

    internal static bool HasImageMenu(Control control) =>
        control is Border frame && !IsTouchFirstPlatform && frame.GetValue(ImageFrameInfoProperty) is { Image.Source: not null };

    private (Border Frame, IPointer Pointer, Point At)? _pressedImage;
    private bool _hasImageReleaseHandler;

    private void EnsureImageReleaseHandler()
    {
        if (_hasImageReleaseHandler)
            return;
        _hasImageReleaseHandler = true;
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (_pressedImage is not { } pressed)
                return;
            _pressedImage = null;
            var travel = e.GetPosition(pressed.Frame) - pressed.At;
            if (e.Pointer == pressed.Pointer
                && Math.Abs(travel.X) + Math.Abs(travel.Y) <= 8
                && new Rect(pressed.Frame.Bounds.Size).Contains(e.GetPosition(pressed.Frame)))
            {
                OpenMarkdownImageViewer(pressed.Frame);
            }
        }, handledEventsToo: true);
    }

    /// <summary>The slim bar under a picture's name, or over its viewer's words, while the picture loads.</summary>
    internal static ProgressBar CreateImageProgress() => new()
    {
        IsIndeterminate = true,
        Width = 88,
        Height = 3,
        MinHeight = 3,
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(12, 0, 12, 10),
    };

    private Button CreateImageFrameAction(string name, Geometry icon, string label)
    {
        var button = new Button
        {
            Name = name,
            Theme = this.PieceTheme("StrataMarkdownImageAction"),
            Content = new StrataLineIcon { Data = icon, Width = 16, Height = 16 },
        };
        button.Classes.Add("strata-md-image-expand");
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        return button;
    }

    private static bool IsInsideButton(Visual? source, Visual frame)
    {
        for (var current = source; current is not null && current != frame; current = current.GetVisualParent())
        {
            if (current is Button)
                return true;
        }
        return false;
    }

    private Inline CreateImageFallbackInline(string altText, double fontSize)
    {
        var label = string.IsNullOrWhiteSpace(altText) ? UiLabels["imageUnavailable"] : altText;
        return new Run(UiLabels.Format("imageFallback", label))
        {
            FontSize = fontSize,
            FontStyle = FontStyle.Italic,
            TextDecorations = TextDecorations.Underline,
        };
    }

    private async Task PopulateMarkdownImageAsync(
        MarkdownImageCacheEntry cacheEntry,
        Border frame,
        Image image,
        StackPanel loadingContent,
        ProgressBar progress,
        TextBlock placeholder,
        Panel actions,
        string label)
    {
        try
        {
            var bitmap = await cacheEntry.BitmapTask.ConfigureAwait(false);
            if (cacheEntry.IsDisposed)
                return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (cacheEntry.IsDisposed)
                    return;

                image.Source = bitmap;
                image.IsVisible = true;
                image.Opacity = 1;
                loadingContent.IsVisible = false;
                foreach (var action in actions.Children)
                    action.IsVisible = true;
                frame.Cursor = new Cursor(StandardCursorType.Hand);
                AutomationProperties.SetHelpText(
                    frame,
                    UiLabels.Format("imageFrom", cacheEntry.Source.DisplayTarget));
            });
        }
        catch (OperationCanceledException ex)
        {
            if (!cacheEntry.IsDisposed)
            {
                await ShowMarkdownImageFailureAsync(
                    frame,
                    loadingContent,
                    progress,
                    placeholder,
                    label,
                    ex).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (IsRecoverableMarkdownImageFailure(ex))
        {
            await ShowMarkdownImageFailureAsync(
                frame,
                loadingContent,
                progress,
                placeholder,
                label,
                ex).ConfigureAwait(false);
        }
    }

    private async Task ShowMarkdownImageFailureAsync(
        Border frame,
        StackPanel loadingContent,
        ProgressBar progress,
        TextBlock placeholder,
        string label,
        Exception error)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            placeholder.Text = UiLabels.Format("imageFailed", label);
            progress.IsVisible = false;
            loadingContent.IsVisible = true;
            ToolTip.SetTip(frame, error.Message);
            AutomationProperties.SetHelpText(frame, UiLabels.Format("imageError", error.Message));
        });
    }

    internal static bool IsRecoverableMarkdownImageFailure(Exception error) =>
        error is HttpRequestException
            or IOException
            or InvalidDataException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or FormatException
            or InvalidOperationException
            or System.Security.SecurityException;

    private string GetMarkdownImageLabel(string altText, MarkdownImageSource source)
    {
        if (!string.IsNullOrWhiteSpace(altText))
            return altText.Trim();

        var candidate = source.LocalPath is { Length: > 0 }
            ? Path.GetFileName(source.LocalPath)
            : Path.GetFileName(source.RemoteUri?.AbsolutePath);
        return string.IsNullOrWhiteSpace(candidate) ? UiLabels["markdownImage"] : Uri.UnescapeDataString(candidate);
    }

    private static bool CanContainInlineImages(MdBlockKind kind) => kind is
        MdBlockKind.Paragraph
        or MdBlockKind.Heading
        or MdBlockKind.Bullet
        or MdBlockKind.NumberedItem
        or MdBlockKind.TaskItem
        or MdBlockKind.Blockquote
        or MdBlockKind.Table
        or MdBlockKind.Footnote;

    private void TrackImageCacheKeys(string text)
    {
        if (string.IsNullOrEmpty(text) || text.IndexOf("![", StringComparison.Ordinal) < 0)
            return;

        var span = text.AsSpan();
        var pos = 0;
        while (pos + 1 < span.Length)
        {
            var relativeStart = span[pos..].IndexOf("![", StringComparison.Ordinal);
            if (relativeStart < 0)
                return;

            var imageStart = pos + relativeStart;
            var bracketClose = FindClosingBracket(span, imageStart + 2);
            if (bracketClose < 0
                || bracketClose + 1 >= span.Length
                || span[bracketClose + 1] != '(')
            {
                pos = imageStart + 2;
                continue;
            }

            var parenClose = FindClosingParen(span, bracketClose + 2);
            if (parenClose < 0)
                return;

            var target = text[(bracketClose + 2)..parenClose];
            if (TryResolveMarkdownImageSource(target, out var source, ImageBaseDirectory))
                _imageKeysUsed.Add(source.CacheKey);

            pos = parenClose + 1;
        }
    }

    internal static bool TryResolveMarkdownImageSource(
        string imageTarget,
        out MarkdownImageSource source,
        string? imageBaseDirectory = null)
    {
        var normalizedTarget = NormalizeLinkTarget(imageTarget);
        if (normalizedTarget.Length >= 2
            && normalizedTarget[0] == '<'
            && normalizedTarget[^1] == '>')
        {
            normalizedTarget = normalizedTarget[1..^1].Trim();
        }

        if (string.IsNullOrWhiteSpace(normalizedTarget))
        {
            source = default;
            return false;
        }

        if (Path.IsPathFullyQualified(normalizedTarget))
        {
            // Markdown may URI-escape a local path; preserve an existing literal filename.
            if (normalizedTarget.Contains('%') && !File.Exists(normalizedTarget))
                normalizedTarget = Uri.UnescapeDataString(normalizedTarget);

            var fullPath = Path.GetFullPath(normalizedTarget);
            if (!IsSafeLocalMarkdownImagePath(fullPath))
            {
                source = default;
                return false;
            }

            source = CreateLocalMarkdownImageSource(fullPath);
            return true;
        }

        if (Uri.TryCreate(normalizedTarget, UriKind.Absolute, out var absoluteUri))
        {
            if (string.Equals(absoluteUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                || string.Equals(absoluteUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || OperatingSystem.IsBrowser()
                && string.Equals(absoluteUri.Scheme, "blob", StringComparison.OrdinalIgnoreCase))
            {
                source = new MarkdownImageSource(
                    absoluteUri.AbsoluteUri,
                    absoluteUri.AbsoluteUri,
                    absoluteUri,
                    null);
                return true;
            }

            if (absoluteUri.IsFile)
            {
                if (!string.IsNullOrEmpty(absoluteUri.Host) || absoluteUri.IsUnc)
                {
                    source = default;
                    return false;
                }

                var fullPath = Path.GetFullPath(absoluteUri.LocalPath);
                if (!IsSafeLocalMarkdownImagePath(fullPath))
                {
                    source = default;
                    return false;
                }

                source = CreateLocalMarkdownImageSource(fullPath);
                return true;
            }

            source = default;
            return false;
        }

        var resolvedPath = imageBaseDirectory is null
            ? ResolveLocalPath(normalizedTarget)
            : Path.GetFullPath(Uri.UnescapeDataString(normalizedTarget), imageBaseDirectory);
        if (!string.IsNullOrWhiteSpace(resolvedPath))
        {
            var fullPath = Path.GetFullPath(resolvedPath);
            if (!IsSafeLocalMarkdownImagePath(fullPath))
            {
                source = default;
                return false;
            }

            source = CreateLocalMarkdownImageSource(fullPath);
            return true;
        }

        source = default;
        return false;
    }

    private static MarkdownImageSource CreateLocalMarkdownImageSource(string fullPath) =>
        new($"file:{fullPath}", fullPath, null, fullPath);

    private static bool IsSafeLocalMarkdownImagePath(string fullPath)
    {
        if (!Path.IsPathFullyQualified(fullPath))
            return false;

        if (!OperatingSystem.IsWindows())
            return !fullPath.StartsWith("//", StringComparison.Ordinal);

        return !fullPath.StartsWith(@"\\", StringComparison.Ordinal)
            && !fullPath.StartsWith(@"//", StringComparison.Ordinal)
            && !fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)
            && !fullPath.StartsWith(@"\\.\", StringComparison.Ordinal);
    }

    private static HttpClient CreateMarkdownImageHttpClient()
    {
        if (OperatingSystem.IsBrowser())
        {
            return new HttpClient
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
        }

        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectCallback = ConnectToPublicMarkdownImageHostAsync,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "StrataMarkdown/1.0 (+https://github.com/adirh3/Strata)");
        return client;
    }

    internal static async Task<Bitmap> LoadMarkdownImageAsync(
        string imageTarget,
        CancellationToken cancellationToken = default,
        PixelSize? decodeBounds = null)
    {
        if (!TryResolveMarkdownImageSource(imageTarget, out var source))
            throw new NotSupportedException(InteractiveLabels.Current.Format("imageUnsupportedSource", imageTarget));

        using var componentGate = new SemaphoreSlim(
            MaxConcurrentMarkdownImagesPerComponent,
            MaxConcurrentMarkdownImagesPerComponent);
        return await LoadMarkdownImageAsync(source, componentGate, cancellationToken, decodeBounds).ConfigureAwait(false);
    }

    private Task<Bitmap> LoadMarkdownImageForControlAsync(
        MarkdownImageSource source,
        CancellationToken cancellationToken) =>
        LoadMarkdownImageAsync(source, _imageDownloadGate, cancellationToken);

    private static Task<Bitmap> LoadMarkdownImageAsync(
        MarkdownImageSource source,
        SemaphoreSlim componentGate,
        CancellationToken cancellationToken,
        PixelSize? decodeBounds = null) =>
        ReadMarkdownImageAsync(
            source,
            componentGate,
            imageData => DecodeMarkdownImage(imageData, decodeBounds),
            cancellationToken);

    /// <summary>
    /// The image's own bytes, as its file or server has them: what Copy, Save and Share hand on, rather
    /// than the decoded preview, which is scaled to the transcript.
    /// </summary>
    internal static Task<byte[]> ReadMarkdownImageBytesAsync(
        MarkdownImageSource source,
        SemaphoreSlim componentGate,
        CancellationToken cancellationToken) =>
        ReadMarkdownImageAsync(
            source,
            componentGate,
            static imageData =>
            {
                if (!imageData.TryGetBuffer(out var buffer)
                    || !TryReadMarkdownImageDimensions(
                        buffer.Array.AsSpan(buffer.Offset, checked((int)imageData.Length)),
                        out _))
                {
                    throw new InvalidDataException(InteractiveLabels.Current["imageInvalidFormat"]);
                }
                return imageData.ToArray();
            },
            cancellationToken);

    private static async Task<T> ReadMarkdownImageAsync<T>(
        MarkdownImageSource source,
        SemaphoreSlim componentGate,
        Func<MemoryStream, T> consume,
        CancellationToken cancellationToken)
    {
        if (source.RemoteUri is { } remoteUri)
        {
            return await ReadRemoteMarkdownImageAsync(
                remoteUri,
                componentGate,
                consume,
                cancellationToken).ConfigureAwait(false);
        }

        var localPath = source.LocalPath
            ?? throw new InvalidOperationException(InteractiveLabels.Current["imageSourceRequired"]);
        var fileInfo = new FileInfo(localPath);
        if (!fileInfo.Exists)
            throw new FileNotFoundException(InteractiveLabels.Current["imageFileNotFound"], localPath);

        await using var fileStream = new FileStream(
            localPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var localImageData = await ReadMarkdownImageDataAsync(
            fileStream,
            fileInfo.Length,
            cancellationToken).ConfigureAwait(false);
        return consume(localImageData);
    }

    private static async Task<T> ReadRemoteMarkdownImageAsync<T>(
        Uri remoteUri,
        SemaphoreSlim componentGate,
        Func<MemoryStream, T> consume,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await ReadRemoteMarkdownImageOnceAsync(
                        remoteUri,
                        componentGate,
                        consume,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ShouldRetryRemoteMarkdownImageFailure(
                       ex,
                       attempt,
                       cancellationToken))
            {
                await Task.Delay(MarkdownImageRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task<T> ReadRemoteMarkdownImageOnceAsync<T>(
        Uri remoteUri,
        SemaphoreSlim componentGate,
        Func<MemoryStream, T> consume,
        CancellationToken cancellationToken)
    {
        await componentGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            requestTimeout.CancelAfter(MarkdownImageRequestTimeout);
            var requestToken = requestTimeout.Token;

            using var responseLease = await GetRemoteMarkdownImageResponseAsync(
                remoteUri,
                requestToken).ConfigureAwait(false);
            var response = responseLease.Response;
            response.EnsureSuccessStatusCode();

            await using var responseStream = await response.Content
                .ReadAsStreamAsync(requestToken)
                .ConfigureAwait(false);
            using var imageData = await ReadMarkdownImageDataAsync(
                responseStream,
                response.Content.Headers.ContentLength,
                requestToken).ConfigureAwait(false);
            return consume(imageData);
        }
        finally
        {
            componentGate.Release();
        }
    }

    internal static bool ShouldRetryRemoteMarkdownImageFailure(
        Exception error,
        int attempt,
        CancellationToken cancellationToken = default)
    {
        if (attempt >= MaxRemoteMarkdownImageAttempts - 1 || cancellationToken.IsCancellationRequested)
            return false;

        if (error is OperationCanceledException or IOException)
            return true;

        if (error is not HttpRequestException requestError)
            return false;

        if (requestError.StatusCode is { } statusCode)
        {
            return statusCode is HttpStatusCode.RequestTimeout
                    or HttpStatusCode.TooManyRequests
                || (int)statusCode >= 500;
        }

        for (Exception? current = requestError; current is not null; current = current.InnerException)
        {
            if (current is SocketException or IOException)
                return true;
        }

        return false;
    }

    internal static bool IsTransientMarkdownImageFailure(Exception error)
    {
        if (error is OperationCanceledException or IOException)
            return true;

        if (error is not HttpRequestException requestError)
            return false;

        if (requestError.StatusCode is not { } statusCode)
            return true;

        return statusCode is HttpStatusCode.RequestTimeout
                or HttpStatusCode.TooManyRequests
            || (int)statusCode >= 500;
    }

    internal static string? GetRemoteMarkdownImageHostKey(Uri uri) =>
        string.Equals(uri.Scheme, "blob", StringComparison.OrdinalIgnoreCase)
            ? null
            : $"{uri.Scheme.ToLowerInvariant()}://{uri.IdnHost.ToLowerInvariant()}:{uri.Port}";

    internal static TimeSpan GetRemoteMarkdownImageDelaySlice(TimeSpan delay) =>
        delay > MarkdownImageMaxDelaySlice ? MarkdownImageMaxDelaySlice : delay;

    internal static TimeSpan GetRemoteMarkdownImageCooldown(
        HttpResponseMessage response,
        DateTimeOffset now)
    {
        if (response.StatusCode is not HttpStatusCode.TooManyRequests
            and not HttpStatusCode.ServiceUnavailable)
        {
            return TimeSpan.Zero;
        }

        if (response.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
            return delta;

        if (response.Headers.RetryAfter?.Date is { } retryDate && retryDate > now)
            return retryDate - now;

        return MarkdownImageDefaultRateLimitCooldown;
    }

    private static MarkdownImageHostLimiter? GetRemoteMarkdownImageHostLimiter(Uri uri)
    {
        var hostKey = GetRemoteMarkdownImageHostKey(uri);
        return hostKey is null
            ? null
            : MarkdownImageHostLimiters.GetOrAdd(
                hostKey,
                static _ => new MarkdownImageHostLimiter());
    }

    private static async Task<MarkdownImageResponseLease> GetRemoteMarkdownImageResponseAsync(
        Uri initialUri,
        CancellationToken cancellationToken,
        string? accept = null)
    {
        var currentUri = initialUri;
        for (var redirect = 0; redirect <= MaxMarkdownImageRedirects; redirect++)
        {
            if (!IsAllowedRemoteMarkdownImageUri(currentUri))
                throw new HttpRequestException(InteractiveLabels.Current["imagePublicAddressRequired"]);

            var hostLimiter = GetRemoteMarkdownImageHostLimiter(currentUri);
            if (hostLimiter is not null)
                await hostLimiter.EnterAsync(cancellationToken).ConfigureAwait(false);
            HttpResponseMessage? response = null;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                if (accept is not null)
                    request.Headers.TryAddWithoutValidation("Accept", accept);
                response = await MarkdownImageHttpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);

                var cooldown = GetRemoteMarkdownImageCooldown(response, DateTimeOffset.UtcNow);
                if (cooldown > TimeSpan.Zero)
                    hostLimiter?.Delay(cooldown);

                if ((int)response.StatusCode is >= 300 and < 400
                    && response.Headers.Location is { } location)
                {
                    if (redirect == MaxMarkdownImageRedirects)
                        throw new HttpRequestException(InteractiveLabels.Current["imageTooManyRedirects"]);

                    var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    response.Dispose();
                    response = null;
                    hostLimiter?.Release();
                    currentUri = nextUri;
                    continue;
                }

                return new MarkdownImageResponseLease(response, hostLimiter);
            }
            catch
            {
                response?.Dispose();
                hostLimiter?.Release();
                throw;
            }
        }

        throw new HttpRequestException(InteractiveLabels.Current["imageTooManyRedirects"]);
    }

    internal static async Task<MarkdownImageDownload> DownloadPublicMarkdownImageAsync(
        Uri remoteUri,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(MarkdownImageRequestTimeout);
                using var lease = await GetRemoteMarkdownImageResponseAsync(remoteUri, timeout.Token)
                    .ConfigureAwait(false);
                lease.Response.EnsureSuccessStatusCode();
                await using var source = await lease.Response.Content
                    .ReadAsStreamAsync(timeout.Token)
                    .ConfigureAwait(false);
                using var imageData = await ReadMarkdownImageDataAsync(
                        source,
                        lease.Response.Content.Headers.ContentLength,
                        timeout.Token)
                    .ConfigureAwait(false);
                using var decoded = DecodeMarkdownImage(imageData);
                return new MarkdownImageDownload(
                    imageData.ToArray(),
                    lease.Response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream");
            }
            catch (Exception error) when (ShouldRetryRemoteMarkdownImageFailure(
                       error,
                       attempt,
                       cancellationToken))
            {
                await Task.Delay(MarkdownImageRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async ValueTask<Stream> ConnectToPublicMarkdownImageHostAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var addresses = await ResolvePublicRemoteImageAddressesAsync(
            context.DnsEndPoint.Host,
            cancellationToken).ConfigureAwait(false);
        Exception? lastError = null;

        foreach (var address in GetMarkdownImageConnectionOrder(addresses))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            var ownershipTransferred = false;
            try
            {
                using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attemptTimeout.CancelAfter(TimeSpan.FromSeconds(5));

                await socket.ConnectAsync(
                    new IPEndPoint(address, context.DnsEndPoint.Port),
                    attemptTimeout.Token).ConfigureAwait(false);
                var stream = new NetworkStream(socket, ownsSocket: true);
                ownershipTransferred = true;
                return stream;
            }
            catch (SocketException ex)
            {
                lastError = ex;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = ex;
            }
            finally
            {
                if (!ownershipTransferred)
                    socket.Dispose();
            }
        }

        throw new HttpRequestException(
            InteractiveLabels.Current.Format("imageConnectFailed", context.DnsEndPoint.Host),
            lastError);
    }

    private static IPAddress[] GetMarkdownImageConnectionOrder(IPAddress[] addresses)
    {
        var ipv4 = addresses
            .Where(static address => address.AddressFamily == AddressFamily.InterNetwork)
            .ToArray();
        var ipv6 = addresses
            .Where(static address => address.AddressFamily == AddressFamily.InterNetworkV6)
            .ToArray();
        var preferIpv6 = addresses[0].AddressFamily == AddressFamily.InterNetworkV6;
        var ordered = new List<IPAddress>(addresses.Length);

        for (var index = 0; index < Math.Max(ipv4.Length, ipv6.Length); index++)
        {
            if (preferIpv6)
            {
                if (index < ipv6.Length)
                    ordered.Add(ipv6[index]);
                if (index < ipv4.Length)
                    ordered.Add(ipv4[index]);
            }
            else
            {
                if (index < ipv4.Length)
                    ordered.Add(ipv4[index]);
                if (index < ipv6.Length)
                    ordered.Add(ipv6[index]);
            }
        }

        return ordered.ToArray();
    }

    internal static async Task<bool> IsPublicRemoteImageUriAsync(
        Uri uri,
        CancellationToken cancellationToken = default)
    {
        if (!IsAllowedRemoteMarkdownImageUri(uri))
            return false;

        if (OperatingSystem.IsBrowser())
            return true;

        try
        {
            await ResolvePublicRemoteImageAddressesAsync(uri.DnsSafeHost, cancellationToken)
                .ConfigureAwait(false);
            return true;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    private static bool IsAllowedRemoteMarkdownImageUri(Uri uri) =>
        (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
         || string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
         || OperatingSystem.IsBrowser()
         && string.Equals(uri.Scheme, "blob", StringComparison.OrdinalIgnoreCase))
        && (OperatingSystem.IsBrowser()
            || !uri.IsLoopback
            && string.IsNullOrEmpty(uri.UserInfo)
            && !string.Equals(uri.DnsSafeHost, "localhost", StringComparison.OrdinalIgnoreCase));

    private static async Task<IPAddress[]> ResolvePublicRemoteImageAddressesAsync(
        string host,
        CancellationToken cancellationToken)
    {
        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var address))
        {
            addresses = [address];
        }
        else
        {
            try
            {
                addresses = await Dns.GetHostAddressesAsync(host, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SocketException ex)
            {
                throw new HttpRequestException(InteractiveLabels.Current.Format("imageResolveFailed", host), ex);
            }
        }

        if (addresses.Length == 0)
            throw new HttpRequestException(InteractiveLabels.Current.Format("imageHostUnresolved", host));

        foreach (var candidate in addresses)
        {
            if (!IsPublicInternetAddress(candidate))
                throw new HttpRequestException(
                    InteractiveLabels.Current.Format("imageHostNotPublic", host));
        }

        return addresses;
    }

    private static bool IsPublicInternetAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] != 0
                && bytes[0] != 10
                && bytes[0] != 127
                && !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
                && !(bytes[0] == 169 && bytes[1] == 254)
                && !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                && !(bytes[0] == 192 && bytes[1] == 168)
                && !(bytes[0] == 198 && bytes[1] is 18 or 19)
                && bytes[0] < 224;
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6
            || IPAddress.IsLoopback(address)
            || address.Equals(IPAddress.IPv6Any)
            || address.Equals(IPAddress.IPv6None)
            || address.IsIPv6LinkLocal
            || address.IsIPv6Multicast
            || address.IsIPv6SiteLocal)
        {
            return false;
        }

        var ipv6 = address.GetAddressBytes();
        return (ipv6[0] & 0xFE) != 0xFC
            && !(ipv6[0] == 0x20
                 && ipv6[1] == 0x01
                 && ipv6[2] == 0x0D
                 && ipv6[3] == 0xB8);
    }

    private static async Task<MemoryStream> ReadMarkdownImageDataAsync(
        Stream source,
        long? knownLength,
        CancellationToken cancellationToken)
    {
        if (knownLength > MaxMarkdownImageBytes)
            throw new InvalidDataException(InteractiveLabels.Current.Format("imageTooLarge", MaxMarkdownImageBytes / (1024 * 1024)));

        var capacity = knownLength is > 0 and <= int.MaxValue ? (int)knownLength.Value : 0;
        var destination = new MemoryStream(capacity);
        var buffer = new byte[81920];
        var completed = false;

        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;

                if (destination.Length + read > MaxMarkdownImageBytes)
                    throw new InvalidDataException(InteractiveLabels.Current.Format("imageTooLarge", MaxMarkdownImageBytes / (1024 * 1024)));

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }

            destination.Position = 0;
            completed = true;
            return destination;
        }
        finally
        {
            if (!completed)
                destination.Dispose();
        }
    }

    /// <summary>
    /// A picture's bytes, decoded as an image read from a file or server is: only the picture formats
    /// markdown shows, no larger than <see cref="MaxMarkdownImageBytes"/>, scaled to fit the bounds.
    /// </summary>
    internal static Bitmap DecodeMarkdownImage(byte[] bytes, PixelSize? decodeBounds = null)
    {
        if (bytes.LongLength > MaxMarkdownImageBytes)
            throw new InvalidDataException(InteractiveLabels.Current.Format("imageTooLarge", MaxMarkdownImageBytes / (1024 * 1024)));
        using var imageData = new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true);
        return DecodeMarkdownImage(imageData, decodeBounds);
    }

    private static Bitmap DecodeMarkdownImage(MemoryStream imageData, PixelSize? decodeBounds = null)
    {
        if (!imageData.TryGetBuffer(out var buffer)
            || !TryReadMarkdownImageDimensions(
                buffer.Array.AsSpan(buffer.Offset, checked((int)imageData.Length)),
                out var pixelSize))
        {
            throw new InvalidDataException(InteractiveLabels.Current["imageInvalidFormat"]);
        }

        var targetWidth = CalculateMarkdownImageDecodeWidth(pixelSize, decodeBounds);
        imageData.Position = 0;
        return Bitmap.DecodeToWidth(
            imageData,
            targetWidth,
            BitmapInterpolationMode.HighQuality);
    }

    internal static int CalculateMarkdownImageDecodeWidth(PixelSize pixelSize, PixelSize? decodeBounds = null)
    {
        if (pixelSize.Width <= 0 || pixelSize.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(pixelSize), InteractiveLabels.Current["imageInvalidDimensions"]);
        if (decodeBounds is { } bounds && (bounds.Width <= 0 || bounds.Height <= 0))
            throw new ArgumentOutOfRangeException(nameof(decodeBounds), InteractiveLabels.Current["imageInvalidDecodeBounds"]);

        double maxWidth = decodeBounds?.Width ?? (int)MaxMarkdownImageWidth;
        double maxHeight = decodeBounds?.Height ?? (int)MaxMarkdownImageHeight;
        var scale = Math.Min(
            1d,
            Math.Min(
                maxWidth / pixelSize.Width,
                maxHeight / pixelSize.Height));
        return Math.Max(1, (int)Math.Round(pixelSize.Width * scale));
    }

    internal static bool TryReadMarkdownImageDimensions(
        ReadOnlySpan<byte> data,
        out PixelSize pixelSize)
    {
        if (TryReadPngDimensions(data, out pixelSize)
            || TryReadJpegDimensions(data, out pixelSize)
            || TryReadGifDimensions(data, out pixelSize)
            || TryReadBmpDimensions(data, out pixelSize)
            || TryReadWebpDimensions(data, out pixelSize))
        {
            return IsValidMarkdownImageSize(pixelSize);
        }

        pixelSize = default;
        return false;
    }

    private static bool TryReadPngDimensions(ReadOnlySpan<byte> data, out PixelSize pixelSize)
    {
        if (data.Length >= 24
            && data[0] == 0x89
            && data[1] == 0x50
            && data[2] == 0x4E
            && data[3] == 0x47
            && data[4] == 0x0D
            && data[5] == 0x0A
            && data[6] == 0x1A
            && data[7] == 0x0A)
        {
            var width = BinaryPrimitives.ReadUInt32BigEndian(data[16..20]);
            var height = BinaryPrimitives.ReadUInt32BigEndian(data[20..24]);
            if (width <= int.MaxValue && height <= int.MaxValue)
            {
                pixelSize = new PixelSize((int)width, (int)height);
                return true;
            }
        }

        pixelSize = default;
        return false;
    }

    private static bool TryReadJpegDimensions(ReadOnlySpan<byte> data, out PixelSize pixelSize)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            pixelSize = default;
            return false;
        }

        var offset = 2;
        while (offset + 3 < data.Length)
        {
            if (data[offset] != 0xFF)
            {
                offset++;
                continue;
            }

            while (offset < data.Length && data[offset] == 0xFF)
                offset++;
            if (offset >= data.Length)
                break;

            var marker = data[offset++];
            if (marker is 0x01 or >= 0xD0 and <= 0xD9)
                continue;

            if (offset + 1 >= data.Length)
                break;

            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(data[offset..(offset + 2)]);
            if (segmentLength < 2 || offset + segmentLength > data.Length)
                break;

            if (IsJpegStartOfFrame(marker) && segmentLength >= 7)
            {
                var height = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 3)..(offset + 5)]);
                var width = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 5)..(offset + 7)]);
                pixelSize = new PixelSize(width, height);
                return true;
            }

            offset += segmentLength;
        }

        pixelSize = default;
        return false;
    }

    private static bool IsJpegStartOfFrame(byte marker) =>
        marker is >= 0xC0 and <= 0xC3
            or >= 0xC5 and <= 0xC7
            or >= 0xC9 and <= 0xCB
            or >= 0xCD and <= 0xCF;

    private static bool TryReadGifDimensions(ReadOnlySpan<byte> data, out PixelSize pixelSize)
    {
        if (data.Length >= 10
            && (data[..6].SequenceEqual("GIF87a"u8)
                || data[..6].SequenceEqual("GIF89a"u8)))
        {
            var width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..8]);
            var height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..10]);
            pixelSize = new PixelSize(width, height);
            return true;
        }

        pixelSize = default;
        return false;
    }

    private static bool TryReadBmpDimensions(ReadOnlySpan<byte> data, out PixelSize pixelSize)
    {
        if (data.Length >= 26
            && data[0] == (byte)'B'
            && data[1] == (byte)'M'
            && BinaryPrimitives.ReadUInt32LittleEndian(data[14..18]) >= 40)
        {
            var width = BinaryPrimitives.ReadInt32LittleEndian(data[18..22]);
            var rawHeight = BinaryPrimitives.ReadInt32LittleEndian(data[22..26]);
            if (width > 0 && rawHeight != int.MinValue)
            {
                pixelSize = new PixelSize(width, Math.Abs(rawHeight));
                return true;
            }
        }

        pixelSize = default;
        return false;
    }

    private static bool TryReadWebpDimensions(ReadOnlySpan<byte> data, out PixelSize pixelSize)
    {
        if (data.Length < 30
            || !data[..4].SequenceEqual("RIFF"u8)
            || !data[8..12].SequenceEqual("WEBP"u8))
        {
            pixelSize = default;
            return false;
        }

        if (data[12..16].SequenceEqual("VP8X"u8))
        {
            pixelSize = new PixelSize(
                1 + ReadUInt24LittleEndian(data[24..27]),
                1 + ReadUInt24LittleEndian(data[27..30]));
            return true;
        }

        if (data[12..16].SequenceEqual("VP8L"u8) && data[20] == 0x2F)
        {
            var width = 1 + data[21] + ((data[22] & 0x3F) << 8);
            var height = 1
                + ((data[22] & 0xC0) >> 6)
                + (data[23] << 2)
                + ((data[24] & 0x0F) << 10);
            pixelSize = new PixelSize(width, height);
            return true;
        }

        if (data[12..16].SequenceEqual("VP8 "u8)
            && data[23] == 0x9D
            && data[24] == 0x01
            && data[25] == 0x2A)
        {
            var width = BinaryPrimitives.ReadUInt16LittleEndian(data[26..28]) & 0x3FFF;
            var height = BinaryPrimitives.ReadUInt16LittleEndian(data[28..30]) & 0x3FFF;
            pixelSize = new PixelSize(width, height);
            return true;
        }

        pixelSize = default;
        return false;
    }

    private static int ReadUInt24LittleEndian(ReadOnlySpan<byte> data) =>
        data[0] | (data[1] << 8) | (data[2] << 16);

    private static bool IsValidMarkdownImageSize(PixelSize pixelSize) =>
        pixelSize.Width is > 0 and <= 1_000_000
        && pixelSize.Height is > 0 and <= 1_000_000;

    private void EvictStaleImageCache()
    {
        if (_imageCache.Count == 0)
            return;

        _evictBuffer.Clear();
        foreach (var key in _imageCache.Keys)
        {
            if (!_imageKeysUsed.Contains(key))
                _evictBuffer.Add(key);
        }

        foreach (var key in _evictBuffer)
        {
            if (_expandedImageViewer?.Shows(key) == true)
                _expandedImageViewer.Close();
            if (_imageCache.Remove(key, out var cacheEntry))
                cacheEntry.Dispose();
        }
    }

    private bool HasRetryReadyImageEntries() =>
        _imageCache.Values.Any(static entry => entry.IsRetryReady);

    private void ClearImageCache()
    {
        _expandedImageViewer?.Close(restoreFocus: false);
        foreach (var cacheEntry in _imageCache.Values)
            cacheEntry.Dispose();

        _imageCache.Clear();
    }

    private sealed class MarkdownImageHostLimiter
    {
        private readonly SemaphoreSlim _gate =
            new(MaxConcurrentMarkdownImagesPerHost, MaxConcurrentMarkdownImagesPerHost);
        private readonly object _scheduleLock = new();
        private DateTimeOffset _nextRequestAt;

        public async Task EnterAsync(CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await WaitForRequestSlotAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                _gate.Release();
                throw;
            }
        }

        public void Delay(TimeSpan delay)
        {
            lock (_scheduleLock)
            {
                var delayedUntil = DateTimeOffset.UtcNow + delay;
                if (delayedUntil > _nextRequestAt)
                    _nextRequestAt = delayedUntil;
            }
        }

        public void Release() => _gate.Release();

        private async Task WaitForRequestSlotAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                TimeSpan delay;
                lock (_scheduleLock)
                {
                    var now = DateTimeOffset.UtcNow;
                    if (_nextRequestAt <= now)
                    {
                        _nextRequestAt = now + MarkdownImageRequestSpacing;
                        return;
                    }

                    delay = _nextRequestAt - now;
                }

                await Task.Delay(
                    GetRemoteMarkdownImageDelaySlice(delay),
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private sealed class MarkdownImageResponseLease : IDisposable
    {
        private readonly MarkdownImageHostLimiter? _hostLimiter;
        private int _disposed;

        public MarkdownImageResponseLease(
            HttpResponseMessage response,
            MarkdownImageHostLimiter? hostLimiter)
        {
            Response = response;
            _hostLimiter = hostLimiter;
        }

        public HttpResponseMessage Response { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            Response.Dispose();
            _hostLimiter?.Release();
        }
    }

    private sealed class MarkdownImageCacheEntry : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        private long _retryAtUtcTicks;
        private int _disposed;

        public MarkdownImageCacheEntry(
            MarkdownImageSource source,
            Func<MarkdownImageSource, CancellationToken, Task<Bitmap>> loadImageAsync)
        {
            Source = source;
            BitmapTask = LoadAndTrackFailureAsync(loadImageAsync);
        }

        public MarkdownImageSource Source { get; }

        public Task<Bitmap> BitmapTask { get; }

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public bool IsRetryReady
        {
            get
            {
                var retryAtUtcTicks = Volatile.Read(ref _retryAtUtcTicks);
                return retryAtUtcTicks > 0
                    && DateTimeOffset.UtcNow.UtcDateTime.Ticks >= retryAtUtcTicks;
            }
        }

        private async Task<Bitmap> LoadAndTrackFailureAsync(
            Func<MarkdownImageSource, CancellationToken, Task<Bitmap>> loadImageAsync)
        {
            try
            {
                return await loadImageAsync(Source, _cancellation.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (!_cancellation.IsCancellationRequested
                    && IsTransientMarkdownImageFailure(ex))
                {
                    var retryAt = DateTimeOffset.UtcNow + MarkdownImageFailureCacheDuration;
                    Volatile.Write(ref _retryAtUtcTicks, retryAt.UtcDateTime.Ticks);
                }

                throw;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _cancellation.Cancel();
            _ = BitmapTask.ContinueWith(
                static task => task.Result.Dispose(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously | TaskContinuationOptions.OnlyOnRanToCompletion,
                TaskScheduler.Default);
            _cancellation.Dispose();
        }
    }
}
