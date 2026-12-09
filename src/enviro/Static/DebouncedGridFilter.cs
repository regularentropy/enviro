using System.ComponentModel;

namespace enviro.Static;

internal sealed class DebouncedGridFilter : IDisposable
{
    private readonly System.Windows.Forms.Timer _timer;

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

    public void Stop() => _timer.Stop();

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
    }
}
