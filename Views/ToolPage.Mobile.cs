using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TodoApp.Services;
using static TodoApp.Views.ToolUi;

namespace TodoApp.Views;

internal sealed partial class ToolPage
{
    partial void BuildMobile(string id)
    {
        if (id != "Share") return;
        var ip = Combo(L("本机地址", "LAN address"), Array.Empty<object>());
        var mode = Combo(L("方向", "Direction"), [L("电脑接收", "Receive on PC"), L("发送文件到手机", "Send file"), L("发送文字到手机", "Send text")]);
        var input = Input(L("选择文件", "File"));
        var folder = Input(L("接收目录", "Destination"));
        var text = Input(L("文字", "Text"), lines: 3, max: QuickCapture.MaxLength);
        bool dirty = false;
        _draft = () => dirty;
        text.TextChanged += (_, _) => dirty = text.Text.Length > 0;
        var warning = Hint(L("仅用于可信私人网络，HTTP 明文传输。请勿传输敏感资料。单次最多 128 MiB，5 分钟自动关闭。不会修改防火墙。",
            "Trusted LAN only. HTTP is unencrypted. Avoid sensitive content. One transfer up to 128 MiB, expires in 5 minutes. Firewall unchanged."));
        warning.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        var accept = Check(L("我确认当前为可信局域网", "I trust this private LAN"));
        var page = Label("", 16, true, "Accent");
        var code = Label("", 24, true, "TextMain", new Thickness(0, 6, 0, 0));
        var remaining = Hint("");
        var request = Label("", 14, true);
        var received = Hint("");
        var source = Line(input, Btn(L("浏览", "Browse"), () => { if (PickMany(multi: false).FirstOrDefault() is string f) input.Text = f; }));
        var dest = FolderField(L("接收目录 · 使用新的文件名", "Receive in · a new file is created"), folder);
        var message = Field(L("文字将作为 TXT 文件发送", "Save message as TXT"), text);
        var open = Btn(L("显示收到的文件", "Show received file"), () => OpenLocation(received.Text, true));
        var inbox = Btn(Loc.Get("Quick.Inbox"), () => CopyToInbox(InboxClip.Reference(received.Text)));
        var receipt = Btn(L("新建保修记录", "New warranty"), () => Go("Warranty", new ToolInput(Files: [received.Text])));
        var photo = Btn(L("新建物品记录", "New item"), () => Go("Home", new ToolInput(Files: [received.Text])));
        receipt.Visibility = photo.Visibility = received.Visibility = open.Visibility = inbox.Visibility = Visibility.Collapsed;
        PhoneBridge? session = null;
        TaskCompletionSource<bool>? decision = null;
        void Options()
        {
            dest.Visibility = Vis(mode.SelectedIndex == 0);
            source.Visibility = Vis(mode.SelectedIndex == 1);
            message.Visibility = Vis(mode.SelectedIndex == 2);
        }
        void RefreshAddresses()
        {
            var selected = ip.SelectedItem as IPAddress;
            var addresses = AppPaths.IsSandbox ? new[] { IPAddress.Loopback } : PhoneBridge.Interfaces();
            ip.ItemsSource = addresses;
            ip.SelectedIndex = selected == null ? (addresses.Length > 0 ? 0 : -1) : Array.IndexOf(addresses,selected);
            accept.IsChecked = false;
            if (addresses.Length > 0 && ip.SelectedIndex < 0)
                Say(L("之前的网络已断开，请重新选择地址。","The previous network is unavailable. Select an address again."),true);
            if (addresses.Length == 0) Say(L("未发现私人局域网地址，请检查 Wi-Fi。", "No private LAN interface. Check Wi-Fi."), true);
        }
        ip.SelectionChanged += (_, _) => accept.IsChecked = false;
        mode.SelectionChanged += (_, _) => { accept.IsChecked = false; Options(); }; Options();
        var configure = Stack(Line(Field(L("本机地址", "Interface"), ip), Btn(L("列出地址", "List addresses"), RefreshAddresses)),
            Field(L("方向", "Direction"), mode), source, dest, message, warning, accept);
        var approve = Row(Btn(L("允许本次传输", "Allow once"), () => decision?.TrySetResult(true), true),
            Btn(L("拒绝", "Decline"), () => decision?.TrySetResult(false)));
        var qr=new Image{Width=165,Height=165,HorizontalAlignment=HorizontalAlignment.Left,Margin=Gap};
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(qr,System.Windows.Media.BitmapScalingMode.NearestNeighbor);
        System.Windows.Automation.AutomationProperties.SetName(qr,L("扫码打开临时地址","Scan temporary address"));
        var transfer=Hint("");
        var progress=new ProgressBar{Height=7,Maximum=1,Margin=Gap};
        var pairing = Sheet(Stack(Heading(L("用手机扫码或输入地址，再填配对码","Scan or enter the address, then type the code")),
            Line(Stack(page,code,remaining,Btn(L("复制临时地址","Copy temporary URL"),()=>{
                if(session == null || session.Expires <= DateTimeOffset.UtcNow)throw new InvalidDataException(Loc.Get("Box.Stale"));
                Copy(session.Address);
            },id:"CopyTransferAddress"), Hint(L("二维码和复制内容都只含地址。","QR and clipboard contain only the URL."))),qr),
            progress,transfer,request,approve));
        approve.Visibility = pairing.Visibility = Visibility.Collapsed;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void Clock()
        {
            if (session != null)
            {
                int seconds=Math.Max(0,(int)Math.Ceiling((session.Expires-DateTimeOffset.UtcNow).TotalSeconds));
                remaining.Text=L("剩余时间","Time left") + $"   {seconds/60:00}:{seconds%60:00}";
                remaining.SetResourceReference(TextBlock.ForegroundProperty, seconds<=30 ? "Danger" : "TextSub");
            }
        }
        timer.Tick += (_, _) => Clock();
        void Halt()
        {
            timer.Stop();
            decision?.TrySetResult(false);
            session?.Dispose();
            session = null;
            decision = null;
            page.Text = code.Text = remaining.Text = request.Text = "";
            configure.IsEnabled = true;configure.Visibility=Visibility.Visible;qr.Source=null;
            transfer.Text="";progress.Value=0;
            pairing.Visibility = approve.Visibility = Visibility.Collapsed;
            accept.IsChecked = false;
        }

        async Task<bool> Approve(TransferPrompt prompt, CancellationToken token)
        {
            var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || session == null || !Alive || _host.Presenting || !_owner.IsVisible || _owner.ActivePage != this)
                { reply.TrySetResult(false); return; }
                _owner.HideFinder();
                decision = reply;
                request.Text = prompt.Remote + " · " + (prompt.Download ? L("请求下载", "Download") : L("请求发来", "Upload")) +
                    Environment.NewLine + prompt.Name + " · " + ToolFiles.Size(prompt.Bytes);
                approve.Visibility = Visibility.Visible;
                approve.BringIntoView();
                _owner.Activate();
            });
            try { return await reply.Task.WaitAsync(token); }
            finally
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (decision != reply) return;
                    decision = null;
                    approve.Visibility = Visibility.Collapsed;
                    request.Text = "";
                });
            }
        }
        async Task Start()
        {
            if (session != null) return;
            if (ip.SelectedItem is not IPAddress local || accept.IsChecked != true)
                throw new InvalidDataException(L("先选择本机地址并确认可信网络。", "Choose an interface and confirm network trust."));
            var directory = mode.SelectedIndex == 0 ? ToolFiles.LocalPath(folder.Text.Trim()) : null;
            var file = mode.SelectedIndex == 1 ? ToolFiles.LocalPath(input.Text.Trim()) : null;
            var data = mode.SelectedIndex == 2 ? Encoding.UTF8.GetBytes(Required(text.Text, L("文字", "Text"))) : null;
            using var bridge = session = new PhoneBridge(local);
            try
            {
                qr.Source=LocalQr.Address(bridge.Address,5);
                configure.IsEnabled = false; configure.Visibility=Visibility.Collapsed;
                pairing.Visibility = Visibility.Visible;
                receipt.Visibility = photo.Visibility = received.Visibility = open.Visibility = inbox.Visibility = Visibility.Collapsed;
                page.Text = bridge.Address; code.Text = bridge.Code; Clock(); timer.Start();
                Say(AppPaths.IsSandbox ? L("试用模式只允许本机连接", "Preview accepts localhost only") :
                    L("等待手机请求，离开此页将停止传输。", "Waiting for a phone. Leaving the page stops sharing."));
                var notify=new Progress<(long Done,long Total)>(p=>{
                    if(session!=bridge||!Alive||p.Total<=0)return;
                    progress.Value=Math.Clamp(p.Done/(double)p.Total,0,1);
                    transfer.Text=ToolFiles.Size(p.Done)+" / "+ToolFiles.Size(p.Total)+"    "+progress.Value.ToString("P0");
                });
                var done = await bridge.ServeAsync(file, data, directory, Approve,notify);
                if (!Alive || session != bridge) return;
                if (data != null) dirty=false;
                if (done.SavedPath != null)
                {
                    Exported(done.SavedPath);
                    received.Text = done.SavedPath; received.Visibility = open.Visibility = inbox.Visibility = Visibility.Visible;
                    var ext = Path.GetExtension(done.SavedPath).ToLowerInvariant();
                    bool picture = ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".webp";
                    photo.Visibility = Vis(picture && done.Bytes <= 33554432);
                    receipt.Visibility = Vis((picture || ext == ".pdf") && done.Bytes <= 33554432);
                }
                Say(L("传输完成 · ", "Transfer complete · ") + done.Name + " · " + ToolFiles.Size(done.Bytes));
            }
            catch (Exception ex) when (session != bridge || ex is OperationCanceledException)
            { Say(DateTimeOffset.UtcNow>=bridge.Expires?L("会话已过期，重新开启后使用新的配对码。","Session expired. Restart with a new code."):L("临时会话已结束", "Transfer session closed.")); }
            catch(System.Net.Sockets.SocketException){Say(L("连接中断，请检查两端是否在同一网络、地址与防火墙。","Connection ended. Check your LAN, interface and firewall."),true);}
            catch(EndOfStreamException){Say(L("文件传输中断，请重新配对发送。","Transfer interrupted. Pair again and retry."),true);}
            finally { if (session == bridge) Halt(); }
        }
        _leave = Halt; _dispose.Add(Halt);
        Add(configure, Row(AsyncBtn(L("开启一次传输", "Start session"), Start, true, "PhoneStart"), Btn(L("立即关闭", "Stop now"), Halt)),
            pairing, received, Row(open, inbox, receipt, photo),
            Hint(L("手机和电脑需在同一私人网络。仅在本页等待，电脑确认后传输。收到的文件不会自动打开。支持常见文档、图片、音视频和 ZIP。",
                "Use the same LAN. Approve on the PC. Received files never open automatically. Documents, images, media and ZIP are supported.")));
        _activate = arg =>
        {
            if (arg?.Files?.FirstOrDefault() is string path) { mode.SelectedIndex = 1; input.Text = path; }
            if (arg?.Text != null)
            {
                if (arg.Text.Length > QuickCapture.MaxLength) throw new InvalidDataException(Loc.Get("Box.Large"));
                if (dirty && text.Text != arg.Text && !Confirm(L("替换尚未发送的文字？","Replace unsent text?"))) { DeclineInput(); return; }
                mode.SelectedIndex = 2;
                if (text.Text != arg.Text) { text.Text = arg.Text; dirty = false; }
            }
            RefreshAddresses();
        };
    }
}
