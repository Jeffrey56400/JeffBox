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
    string? _renderedLinkBaseDir;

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

        // 链接基目录每次都重新读取：宿主视图切换文档 / 另存为到别的目录时会更新该附加属性，
        // 即使 MdBlock 引用没变，基目录变了也要重建（可点击链接随之增减）
        var linkBaseDir = FindLinkBaseDir();
        if (ReferenceEquals(_renderedBlock, block) && Content != null &&
            string.Equals(_renderedLinkBaseDir, linkBaseDir, StringComparison.OrdinalIgnoreCase))
            return;

        var resolver = ResolveHostResolver();
        if (resolver == null) return;

        _renderedBlock = block;
        _renderedLinkBaseDir = linkBaseDir;
        Content = MarkdownLite.CreateElement(block, resolver, linkBaseDir);
    }

    /// <summary>
    /// 读取宿主 ItemsControl（即持有 image resolver 的那个）上的 MarkdownLite.LinkBaseDir 附加属性
    /// （当前文档所在目录）。未设置时返回 null，相对链接随之降级为纯文本。
    /// </summary>
    string? FindLinkBaseDir()
    {
        DependencyObject? cur = this;
        while (cur != null)
        {
            if (cur is ItemsControl ic && ic.Tag is Func<string, string?>)
                return ic.GetValue(MarkdownLite.LinkBaseDirProperty) as string;
            cur = VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
        }
        return null;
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
