using System.Text;
using System.Windows.Automation;

// UIA probe for driving/observing UdpNicTester windows (read/write via UI Automation).
// Usage:
//   UiaProbe dump <pid>
//   UiaProbe list
//   UiaProbe set <pid> <automationId> <value>
//   UiaProbe select <pid> <automationId> <itemName>
//   UiaProbe click <pid> <automationId>
//   UiaProbe log <pid> [automationId]
//   UiaProbe watch <pid> <seconds> [automationId]
//   UiaProbe text <pid> <automationId>
Console.OutputEncoding = Encoding.UTF8;

static AutomationElement? FindWindow(int pid)
{
    var root = AutomationElement.RootElement;
    var cond = new PropertyCondition(AutomationElement.ProcessIdProperty, pid);
    var all = root.FindAll(TreeScope.Children, cond);
    // Optional title filter via UIAPROBE_TITLE: disambiguates multiple windows in one process.
    string? titleFilter = Environment.GetEnvironmentVariable("UIAPROBE_TITLE");
    if (!string.IsNullOrEmpty(titleFilter))
    {
        foreach (var w in all.Cast<AutomationElement>())
        {
            if (w.Current.Name.Contains(titleFilter, StringComparison.OrdinalIgnoreCase))
                return w;
        }
        throw new InvalidOperationException($"No window titled like '{titleFilter}' for pid {pid}");
    }
    // Pick the top-level window with the richest UIA tree (the real WPF window),
    // not hidden helper windows (CiceroUIWndFrame, etc.).
    AutomationElement? best = null;
    int bestCount = -1;
    foreach (var w in all.Cast<AutomationElement>())
    {
        if (w.Current.NativeWindowHandle == 0) continue;
        int count = w.FindAll(TreeScope.Descendants, Condition.TrueCondition).Count;
        if (count > bestCount) { bestCount = count; best = w; }
    }
    return best;
}

static List<AutomationElement> Descendants(AutomationElement win)
{
    var all = win.FindAll(TreeScope.Descendants, Condition.TrueCondition);
    return all.Cast<AutomationElement>().ToList();
}

static AutomationElement? FindById(AutomationElement win, string id)
{
    var cond = new PropertyCondition(AutomationElement.AutomationIdProperty, id);
    return win.FindFirst(TreeScope.Descendants, cond);
}

static string SafeValue(AutomationElement e)
{
    if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) && vp is ValuePattern v)
        return v.Current.Value;
    if (e.TryGetCurrentPattern(TextPattern.Pattern, out var tp) && tp is TextPattern t)
        return t.DocumentRange.GetText(-1);
    return "";
}

static void SetValue(AutomationElement e, string value)
{
    if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) && vp is ValuePattern v)
    {
        v.SetValue(value);
        return;
    }
    throw new InvalidOperationException($"No ValuePattern on {e.Current.AutomationId} ({e.Current.ControlType.ProgrammaticName})");
}

static void Invoke(AutomationElement e)
{
    if (e.TryGetCurrentPattern(InvokePattern.Pattern, out var ip) && ip is InvokePattern i)
    {
        i.Invoke();
        return;
    }
    throw new InvalidOperationException($"No InvokePattern on {e.Current.AutomationId} ({e.Current.ControlType.ProgrammaticName})");
}

static void SelectItem(AutomationElement win, string id, string itemName)
{
    var combo = FindById(win, id) ?? throw new InvalidOperationException($"Combo {id} not found");
    if (!combo.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var ep) || ep is not ExpandCollapsePattern expand)
        throw new InvalidOperationException($"No ExpandCollapsePattern on {id}");
    expand.Expand();
    Thread.Sleep(150);
    var items = combo.FindAll(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
    foreach (var item in items.Cast<AutomationElement>())
    {
        if (!item.Current.Name.Contains(itemName, StringComparison.OrdinalIgnoreCase)) continue;
        if (item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sp) && sp is SelectionItemPattern sel)
        {
            sel.Select();
            Console.WriteLine($"SELECTED {id} -> {item.Current.Name}");
            expand.Collapse();
            return;
        }
    }
    expand.Collapse();
    throw new InvalidOperationException($"Item '{itemName}' not found in {id}");
}

var argv = Environment.GetCommandLineArgs().Skip(1).ToArray();
if (argv.Length == 0) { Console.WriteLine("NO COMMAND"); return; }

switch (argv[0])
{
    case "list":
    {
        var root = AutomationElement.RootElement;
        var wins = root.FindAll(TreeScope.Children, Condition.TrueCondition);
        foreach (var w in wins.Cast<AutomationElement>())
        {
            if (w.Current.ProcessId <= 0 || string.IsNullOrEmpty(w.Current.Name)) continue;
            Console.WriteLine($"PID={w.Current.ProcessId} NAME={w.Current.Name} HWND={w.Current.NativeWindowHandle}");
        }
        break;
    }
    case "udpprobe":
    {
        // Detect whether a UDP port is listening on a remote host.
        // A socket WITHOUT SIO_UDP_CONNRESET gets SocketError.ConnectionReset
        // when an ICMP Port Unreachable comes back => no listener.
        string host = argv[1];
        int port = int.Parse(argv[2]);
        using var sock = new System.Net.Sockets.Socket(
            System.Net.Sockets.AddressFamily.InterNetwork,
            System.Net.Sockets.SocketType.Dgram,
            System.Net.Sockets.ProtocolType.Udp);
        sock.ReceiveTimeout = 2500;
        var target = new System.Net.IPEndPoint(System.Net.IPAddress.Parse(host), port);
        var payload = new byte[64];
        new Random().NextBytes(payload);
        sock.SendTo(payload, target);
        Console.WriteLine($"PROBE sent {payload.Length}B to {host}:{port}");
        try
        {
            var buf = new byte[1024];
            System.Net.EndPoint from = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
            int n = sock.ReceiveFrom(buf, ref from);
            Console.WriteLine($"REPLY {n}B from {from} (unexpected for UDP echo-free probe)");
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            if (ex.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionReset)
                Console.WriteLine($"RESULT NO_LISTENER - ICMP Port Unreachable from {host}:{port} ({(int)ex.SocketErrorCode} {ex.SocketErrorCode})");
            else if (ex.SocketErrorCode == System.Net.Sockets.SocketError.TimedOut)
                Console.WriteLine($"RESULT INDETERMINATE - no ICMP reply (listener may exist, or ICMP filtered)");
            else
                Console.WriteLine($"RESULT OTHER - {(int)ex.SocketErrorCode} {ex.SocketErrorCode}: {ex.Message}");
        }
        break;
    }
    case "dialogs":
    {
        var root = AutomationElement.RootElement;
        var wins = root.FindAll(TreeScope.Children, Condition.TrueCondition);
        foreach (var w in wins.Cast<AutomationElement>())
        {
            if (w.Current.ProcessId <= 0) continue;
            Console.WriteLine($"PID={w.Current.ProcessId} NAME={w.Current.Name} CLASS={w.Current.ClassName} HWND={w.Current.NativeWindowHandle}");
        }
        break;
    }
    case "dialogclick":
    {
        // click a button by name in any top-level window (for MessageBox confirmations)
        var root = AutomationElement.RootElement;
        var wins = root.FindAll(TreeScope.Children, Condition.TrueCondition);
        bool clicked = false;
        foreach (var w in wins.Cast<AutomationElement>())
        {
            var btns = w.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            foreach (var b in btns.Cast<AutomationElement>())
            {
                if (!b.Current.Name.Equals(argv[1], StringComparison.OrdinalIgnoreCase)) continue;
                if (b.TryGetCurrentPattern(InvokePattern.Pattern, out var ip) && ip is InvokePattern inv)
                {
                    inv.Invoke();
                    Console.WriteLine($"DIALOGCLICK {argv[1]} in window '{w.Current.Name}'");
                    clicked = true;
                    break;
                }
            }
            if (clicked) break;
        }
        if (!clicked) Console.WriteLine($"DIALOGCLICK not found: {argv[1]}");
        break;
    }
    case "snapshot":
    {
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        foreach (var id in new[] { "RemoteIpBox", "RemotePortBox", "SizeBox", "IntervalBox", "BurstBox", "DurationBox",
                                   "ListenPortBox", "TheoryText", "SendPpsText", "SendMbpsText", "SendTotalText", "SendAvgText",
                                   "RecvPpsText", "RecvMbpsText", "RecvLossPpsText", "RecvTotalText", "RecvLostText",
                                   "RecvLossRateText", "RecvExtraText", "LogBox" })
        {
            var e = FindById(win, id);
            string val = e is null ? "<missing>" : SafeValue(e).Replace("\n", "\\n");
            Console.WriteLine($"{id}={val}");
        }
        break;
    }
    case "dump":
    {
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        Console.WriteLine($"WINDOW pid={pid} name={win.Current.Name}");
        foreach (var e in Descendants(win))
        {
            string id = e.Current.AutomationId;
            string name = e.Current.Name;
            string type = e.Current.ControlType.ProgrammaticName;
            string val = SafeValue(e);
            var r = e.Current.BoundingRectangle;
            Console.WriteLine($"{type} | id={id} | name={name} | value={val.Replace("\n", "\\n")} | rect={r.X},{r.Y},{r.Width},{r.Height} | off={e.Current.IsOffscreen}");
        }
        break;
    }
    case "set":
    {
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        var e = FindById(win, argv[2]) ?? throw new InvalidOperationException($"Element {argv[2]} not found");
        SetValue(e, argv[3]);
        Console.WriteLine($"SET {argv[2]} = {argv[3]}");
        break;
    }
    case "type":
    {
        // Set via keyboard so WPF TextChanged fires (ValuePattern.SetValue may not).
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        var e = FindById(win, argv[2]) ?? throw new InvalidOperationException($"Element {argv[2]} not found");
        e.SetFocus();
        Thread.Sleep(80);
        System.Windows.Forms.SendKeys.SendWait("^a");
        Thread.Sleep(60);
        string text = argv[3].Replace("{", "{{}").Replace("}", "{)}").Replace("+", "{+}").Replace("^", "{^}").Replace("%", "{%}").Replace("~", "{~}").Replace("(", "{(}").Replace(")", "{)}");
        System.Windows.Forms.SendKeys.SendWait(text);
        Thread.Sleep(80);
        Console.WriteLine($"TYPE {argv[2]} = {argv[3]}");
        break;
    }
    case "select":
    {
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        SelectItem(win, argv[2], argv[3]);
        break;
    }
    case "selstate":
    {
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        var combo = FindById(win, argv[2]) ?? throw new InvalidOperationException($"Combo {argv[2]} not found");
        ExpandCollapsePattern? expander = null;
        if (combo.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var ep) && ep is ExpandCollapsePattern ex)
        { ex.Expand(); expander = ex; Thread.Sleep(200); }
        var items = combo.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
        int i = 0;
        foreach (var item in items.Cast<AutomationElement>())
        {
            bool selected = false;
            if (item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sp) && sp is SelectionItemPattern s)
                selected = s.Current.IsSelected;
            // item text lives in child Text elements
            string text = "";
            var texts = item.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
            if (texts.Count > 0) text = texts[0].Current.Name;
            Console.WriteLine($"ITEM[{i}] selected={selected} text={text}");
            i++;
        }
        expander?.Collapse();
        break;
    }
    case "keyselect":
    {
        // Select a ComboBox item via real keyboard (Home/ArrowDown/Enter) so WPF
        // SelectionChanged fires. argv[3] = zero-based index.
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        var combo = FindById(win, argv[2]) ?? throw new InvalidOperationException($"Combo {argv[2]} not found");
        combo.SetFocus();
        Thread.Sleep(100);
        System.Windows.Forms.SendKeys.SendWait("{HOME}");
        Thread.Sleep(60);
        int idx = int.Parse(argv[3]);
        for (int i = 0; i < idx; i++)
        {
            System.Windows.Forms.SendKeys.SendWait("{DOWN}");
            Thread.Sleep(40);
        }
        System.Windows.Forms.SendKeys.SendWait("{ENTER}");
        Thread.Sleep(150);
        Console.WriteLine($"KEYSELECT {argv[2]}[{idx}] via keyboard");
        break;
    }
    case "selectidx":
    {
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        var combo = FindById(win, argv[2]) ?? throw new InvalidOperationException($"Combo {argv[2]} not found");
        if (!combo.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var ep) || ep is not ExpandCollapsePattern expand)
            throw new InvalidOperationException($"No ExpandCollapsePattern on {argv[2]}");
        expand.Expand();
        Thread.Sleep(200);
        var items = combo.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
        int idx = int.Parse(argv[3]);
        if (idx < 0 || idx >= items.Count) throw new InvalidOperationException($"Index {idx} out of range (count={items.Count})");
        var item = items[idx];
        if (item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sp) && sp is SelectionItemPattern sel)
        {
            sel.Select();
            Console.WriteLine($"SELECTIDX {argv[2]}[{idx}] -> {item.Current.Name}");
        }
        expand.Collapse();
        break;
    }
    case "tabselect":
    {
        // Select a TabItem via SelectionItemPattern (TabItem has no InvokePattern).
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        var tab = FindById(win, argv[2]) ?? throw new InvalidOperationException($"Tab {argv[2]} not found");
        if (!tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var sp) || sp is not SelectionItemPattern sel)
            throw new InvalidOperationException($"No SelectionItemPattern on {argv[2]}");
        sel.Select();
        Thread.Sleep(150);
        Console.WriteLine($"TABSELECT {argv[2]}");
        break;
    }
    case "items":
    {
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        var combo = FindById(win, argv[2]) ?? throw new InvalidOperationException($"Combo {argv[2]} not found");
        if (combo.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var ep) && ep is ExpandCollapsePattern expand)
        {
            expand.Expand();
            Thread.Sleep(200);
            var items = combo.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
            foreach (var item in items.Cast<AutomationElement>())
                Console.WriteLine($"ITEM name={item.Current.Name}");
            expand.Collapse();
        }
        break;
    }
    case "click":
    {
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        var e = FindById(win, argv[2]) ?? throw new InvalidOperationException($"Element {argv[2]} not found");
        Invoke(e);
        Console.WriteLine($"CLICK {argv[2]}");
        break;
    }
    case "log":
    case "text":
    {
        int pid = int.Parse(argv[1]);
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        string id = argv.Length > 2 ? argv[2] : "LogBox";
        var e = FindById(win, id) ?? throw new InvalidOperationException($"Element {id} not found");
        Console.WriteLine(SafeValue(e));
        break;
    }
    case "watch":
    {
        int pid = int.Parse(argv[1]);
        int seconds = int.Parse(argv[2]);
        string id = argv.Length > 3 ? argv[3] : "LogBox";
        var win = FindWindow(pid) ?? throw new InvalidOperationException($"No window for pid {pid}");
        var e = FindById(win, id) ?? throw new InvalidOperationException($"Element {id} not found");
        string last = "";
        var end = DateTime.Now.AddSeconds(seconds);
        while (DateTime.Now < end)
        {
            string cur = SafeValue(e);
            if (cur != last)
            {
                Console.WriteLine($"--- LOG @ {DateTime.Now:HH:mm:ss.fff} ---");
                Console.WriteLine(cur);
                last = cur;
            }
            Thread.Sleep(200);
        }
        break;
    }
    default:
        Console.WriteLine($"UNKNOWN COMMAND {argv[0]}");
        break;
}
