using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace NetClip.App.Services;

/// <summary>
/// Pools detached <see cref="ListBox"/> row template subtrees across container recycling cycles
/// so Avalonia's <c>VirtualizingStackPanel</c> reuses existing row controls (buttons, checkboxes,
/// icons, text blocks) during scrolling and live search instead of re-instantiating the entire
/// XAML <see cref="DataTemplate"/> on every recycled row.
/// </summary>
public static class ListBoxRowRecyclingHelper
{
    public static void EnableRowTemplateRecycling(ListBox listBox, int maxPoolSize = 24)
    {
        if (listBox.ItemTemplate is not { } inner || inner is PooledRecyclingDataTemplate)
        {
            return;
        }

        var pool = new PooledRecyclingDataTemplate(inner, maxPoolSize);
        listBox.ItemTemplate = pool;

        listBox.AttachedToVisualTree += (_, _) => pool.SetHostAttached(true);
        listBox.DetachedFromVisualTree += (_, _) => pool.SetHostAttached(false);
        if (listBox.IsAttachedToVisualTree())
        {
            pool.SetHostAttached(true);
        }
    }

    private sealed class PooledRecyclingDataTemplate(IDataTemplate inner, int maxPoolSize) : IRecyclingDataTemplate
    {
        private readonly Stack<Control> _pool = new(Math.Clamp(maxPoolSize, 4, 64));
        private readonly HashSet<Control> _pooledSet = new(ReferenceEqualityComparer.Instance);
        private readonly int _maxPoolSize = Math.Clamp(maxPoolSize, 4, 64);
        private bool _hostAttached;

        public void SetHostAttached(bool attached)
        {
            _hostAttached = attached;
            if (!attached)
            {
                _pool.Clear();
                _pooledSet.Clear();
            }
        }

        public Control? Build(object? param) => Build(param, existing: null);

        public Control? Build(object? data, Control? existing)
        {
            if (existing is not null)
            {
                return existing;
            }

            while (_pool.Count > 0)
            {
                var candidate = _pool.Pop();
                _pooledSet.Remove(candidate);
                if (candidate.Parent is null && !candidate.IsAttachedToVisualTree())
                {
                    return candidate;
                }
            }

            var created = inner.Build(data);
            if (created is not null)
            {
                created.DetachedFromLogicalTree += OnRowDetachedFromLogicalTree;
            }

            return created;
        }

        public bool Match(object? data) => inner.Match(data);

        private void OnRowDetachedFromLogicalTree(object? sender, LogicalTreeAttachmentEventArgs e)
        {
            if (!_hostAttached || sender is not Control control)
            {
                return;
            }

            if (_pool.Count < _maxPoolSize && _pooledSet.Add(control))
            {
                _pool.Push(control);
            }
        }
    }
}
