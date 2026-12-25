using FolioEdit.Core.Session;
using FolioEdit.Documents;

namespace FolioEdit.Workspaces;

internal abstract class SplitNode
{
    public SplitBranch? Parent { get; set; }
}

internal sealed class SplitBranch(SplitOrientation orientation, SplitNode first, SplitNode second, double ratio) : SplitNode
{
    public SplitOrientation Orientation { get; set; } = orientation;
    public double Ratio { get; set; } = ratio;
    public SplitNode First { get; set; } = first;
    public SplitNode Second { get; set; } = second;
}

internal sealed class TabEntry(DocumentBuffer doc, TabMode mode)
{
    public DocumentBuffer Doc { get; } = doc;
    public TabMode Mode { get; set; } = mode;
    public ViewState View { get; set; } = new();
    public ViewState? AlternateView { get; set; }
    public bool CanSave => Mode == TabMode.Edit || (Mode == TabMode.Html && Doc.IsDirty);
}

internal sealed class Pane : SplitNode
{
    public List<TabEntry> Tabs { get; } = [];
    public int ActiveIndex { get; set; } = -1;
    public TabEntry? Active => ActiveIndex >= 0 && ActiveIndex < Tabs.Count ? Tabs[ActiveIndex] : null;
}

internal sealed class Workspace
{
    public string Name { get; set; } = "";
    public SplitNode Root { get; set; }
    public Pane Focused { get; set; }

    public Workspace(string name, Pane root)
    {
        Name = name;
        Root = root;
        Focused = root;
    }

    public void CollectPanes(List<Pane> into)
    {
        into.Clear();
        Collect(Root, into);
    }

    public List<Pane> Panes()
    {
        var list = new List<Pane>();
        Collect(Root, list);
        return list;
    }

    private static void Collect(SplitNode node, List<Pane> into)
    {
        if (node is Pane p) { into.Add(p); return; }
        var b = (SplitBranch)node;
        Collect(b.First, into);
        Collect(b.Second, into);
    }

    public int PaneCount => Count(Root);

    private static int Count(SplitNode n) => n is SplitBranch b ? Count(b.First) + Count(b.Second) : 1;

    /// <summary>Replaces <paramref name="pane"/> with a branch holding it and <paramref name="added"/>.</summary>
    public void Split(Pane pane, SplitOrientation orientation, Pane added)
    {
        var parent = pane.Parent;
        var branch = new SplitBranch(orientation, pane, added, 0.5) { Parent = parent };
        pane.Parent = branch;
        added.Parent = branch;
        Replace(parent, pane, branch);
    }

    /// <summary>Removes a pane; its sibling takes the parent's place. Returns the pane that should get focus.</summary>
    public Pane? Remove(Pane pane)
    {
        var parent = pane.Parent;
        if (parent is null) return null;
        var sibling = parent.First == pane ? parent.Second : parent.First;
        sibling.Parent = parent.Parent;
        Replace(parent.Parent, parent, sibling);
        pane.Parent = null;
        var next = FirstPane(sibling);
        if (Focused == pane) Focused = next;
        return next;
    }

    private static Pane FirstPane(SplitNode n) => n is Pane p ? p : FirstPane(((SplitBranch)n).First);

    private void Replace(SplitBranch? parent, SplitNode old, SplitNode replacement)
    {
        if (parent is null) { Root = replacement; return; }
        if (parent.First == old) parent.First = replacement; else parent.Second = replacement;
    }

    public bool Contains(Pane pane)
    {
        SplitNode n = pane;
        while (n.Parent is not null) n = n.Parent;
        return n == Root;
    }

    // ------------------------------------------------------------------ persistence

    public WorkspaceState ToState()
    {
        var panes = Panes();
        return new WorkspaceState
        {
            Name = Name,
            Root = ToState(Root),
            FocusedPane = Math.Max(0, panes.IndexOf(Focused)),
        };
    }

    private static SplitNodeState ToState(SplitNode n)
    {
        if (n is Pane p)
        {
            var ps = new PaneState { ActiveTab = Math.Max(0, p.ActiveIndex) };
            foreach (var t in p.Tabs)
                ps.Tabs.Add(new TabState { DocumentId = t.Doc.Id, Mode = t.Mode, View = t.View.Clone() });
            return new SplitNodeState { Pane = ps };
        }
        var b = (SplitBranch)n;
        return new SplitNodeState { Orientation = b.Orientation, Ratio = b.Ratio, First = ToState(b.First), Second = ToState(b.Second) };
    }

    public static Workspace? FromState(WorkspaceState state, Func<string, DocumentBuffer?> resolve)
    {
        var root = FromState(state.Root, resolve);
        if (root is null) return null;
        var ws = new Workspace(string.IsNullOrWhiteSpace(state.Name) ? "작업" : state.Name, FirstPane(root)) { Root = root };
        var panes = ws.Panes();
        ws.Focused = panes[Math.Clamp(state.FocusedPane, 0, panes.Count - 1)];
        return ws;
    }

    private static SplitNode? FromState(SplitNodeState s, Func<string, DocumentBuffer?> resolve)
    {
        if (s.Pane is { } ps)
        {
            var pane = new Pane();
            foreach (var t in ps.Tabs)
                if (resolve(t.DocumentId) is { } doc)
                    pane.Tabs.Add(new TabEntry(doc, t.Mode) { View = t.View ?? new ViewState() });
            pane.ActiveIndex = pane.Tabs.Count == 0 ? -1 : Math.Clamp(ps.ActiveTab, 0, pane.Tabs.Count - 1);
            return pane;
        }
        if (s.First is null || s.Second is null) return null;
        var a = FromState(s.First, resolve);
        var b = FromState(s.Second, resolve);
        if (a is null) return b;
        if (b is null) return a;
        var branch = new SplitBranch(s.Orientation, a, b, Math.Clamp(double.IsFinite(s.Ratio) ? s.Ratio : 0.5, 0.05, 0.95));
        a.Parent = branch;
        b.Parent = branch;
        return branch;
    }
}
