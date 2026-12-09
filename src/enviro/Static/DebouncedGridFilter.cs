using System.ComponentModel;

namespace enviro.Static;

/// <summary>
/// Debounces text-box filter input (~120 ms) before running a grid filter callback, with an
/// immediate fast path when the trimmed text is empty and no extra restriction is active.
/// </summary>
internal sealed class DebouncedGridFilter : IDisposable
{
    private readonly System.Windows.Forms.Timer _timer;

    /// <summary>
    /// Attaches a debounced <see cref="TextBox.TextChanged"/> handler to <paramref name="filterBox"/>.
    /// </summary>
    public DebouncedGridFilter(
        TextBox filterBox,
        Action applyFilter,
        Func<bool>? hasExtraRestriction = null,
        IContainer? container = null)
    {
        _timer = container is not null
            ? new System.Windows.Forms.Timer(container) { Interval = 120 }
            : new System.Windows.Forms.Timer { Interval = 120 };

        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            applyFilter();
        };

        filterBox.TextChanged += (_, _) =>
        {
            if (filterBox.Text.Trim().Length == 0 && !(hasExtraRestriction?.Invoke() ?? false))
            {
                _timer.Stop();
                applyFilter();
                return;
            }

            _timer.Stop();
            _timer.Start();
        };
    }

    /// <summary>
    /// Stops any pending debounced apply.
    /// </summary>
    public void Stop() => _timer.Stop();

    /// <summary>
    /// Stops and disposes the underlying timer.
    /// </summary>
    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
    }
}
