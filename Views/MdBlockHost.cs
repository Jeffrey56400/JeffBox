using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TodoApp.Views;

/// <summary>
/// 虚拟化预览列表项容器：在 DataTemplate 展开并继承 DataContext（MdBlock）时，
/// 于首次 Measure 之前（OnVisualParentChanged / DataContextChanged / Loaded）即刻填充渲染元素，
/// 避免 ContentPresenter 展开时未触发 DataContextChanged 导致的 0px 空白块问题。
/// </summary>
public sealed class MdBlockHost : ContentControl
{
    MdBlock? _renderedBlock;
    Func<string, string?>? _cachedResolver;

    public MdBlockHost()
    {
        Focusable = false;
        IsTabStop = false;
        DataContextChanged += (_, _) => SyncContent();
        Loaded += (_, _) => SyncContent();
    }

    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        base.OnVisualParentChanged(oldParent);
        SyncContent();
    }

    void SyncContent()
    {
        if (DataContext is not MdBlock block)
        {
            _renderedBlock = null;
            Content = null;
            return;
        }

        if (ReferenceEquals(_renderedBlock, block) && Content != null)
            return;

        var resolver = ResolveHostResolver();
        if (resolver == null) return;

        _renderedBlock = block;
        Content = MarkdownLite.CreateElement(block, resolver);
    }

    Func<string, string?>? ResolveHostResolver()
    {
        if (_cachedResolver != null) return _cachedResolver;
        DependencyObject? cur = this;
        while (cur != null)
        {
            if (cur is ItemsControl ic && ic.Tag is Func<string, string?> r)
            {
                _cachedResolver = r;
                return r;
            }
            cur = VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
        }
        return null;
    }
}
