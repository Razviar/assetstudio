using System.Collections.Generic;
using System.Globalization;
using System.Windows.Forms;

namespace AssetStudio.GUI
{
    /// <summary>
    /// Fills the Dump tab's tree from a <see cref="DumpNode"/>. A node's children are made when it is expanded, a
    /// page of <see cref="DumpNode.PageSize"/> at a time; the rest of a long array waits behind a "more" line that
    /// shows the next page when double-clicked (or Enter). Opening an object with a huge array stays quick.
    /// </summary>
    internal static class DumpTree
    {
        // The child a node with children has until it is first expanded, so the tree draws its expander
        private sealed class Placeholder
        {
            public static readonly Placeholder Instance = new();
        }

        // The line that stands for the children not shown yet
        private sealed class More
        {
            public DumpNode Parent;
            public int Next;
        }

        public static void Show(TreeView tree, DumpNode root)
        {
            tree.BeginUpdate();
            try
            {
                tree.Nodes.Clear();
                if (root != null)
                {
                    var node = Create(root);
                    tree.Nodes.Add(node);
                    node.Expand();
                }
            }
            finally
            {
                tree.EndUpdate();
            }
        }

        public static void Clear(TreeView tree) => tree.Nodes.Clear();

        /// <summary>The DumpNode a tree node shows, or null for a "more" line.</summary>
        public static DumpNode Of(TreeNode node) => node?.Tag as DumpNode;

        /// <summary>For BeforeExpand: makes the first page of the node's children if they are not made yet.</summary>
        public static void LoadChildren(TreeNode node)
        {
            if (node.Nodes.Count != 1 || node.Nodes[0].Tag is not Placeholder || node.Tag is not DumpNode dump)
                return;
            node.TreeView?.BeginUpdate();
            try
            {
                node.Nodes.Clear();
                AddPage(node.Nodes, dump, 0);
            }
            finally
            {
                node.TreeView?.EndUpdate();
            }
        }

        /// <summary>If the node is a "more" line, puts the next page in its place. Returns whether it was one.</summary>
        public static bool ShowMore(TreeNode node)
        {
            if (node?.Tag is not More more)
                return false;
            var tree = node.TreeView;
            var siblings = node.Parent?.Nodes ?? tree.Nodes;
            tree.BeginUpdate();
            try
            {
                node.Remove();
                var added = AddPage(siblings, more.Parent, more.Next);
                if (added.Count > 0)
                    tree.SelectedNode = added[0];
            }
            finally
            {
                tree.EndUpdate();
            }
            return true;
        }

        /// <summary>
        /// Expands the node and what is under it, making nodes until about <paramref name="budget"/> are in the tree.
        /// Returns false when it stopped there: expanding everything of a large object would freeze the window.
        /// </summary>
        public static bool ExpandAll(TreeNode root, int budget)
        {
            var tree = root.TreeView;
            tree.BeginUpdate();
            try
            {
                var made = 0;
                var queue = new Queue<TreeNode>();
                queue.Enqueue(root);
                while (queue.Count > 0)
                {
                    var node = queue.Dequeue();
                    if (node.Tag is not DumpNode dump || !dump.HasChildren)
                        continue;
                    if (made >= budget)
                        return false;
                    var unmade = node.Nodes.Count == 1 && node.Nodes[0].Tag is Placeholder;
                    node.Expand(); // BeforeExpand makes the first page
                    if (unmade)
                        made += node.Nodes.Count;
                    foreach (TreeNode child in node.Nodes)
                        queue.Enqueue(child);
                }
                return true;
            }
            finally
            {
                tree.EndUpdate();
            }
        }

        private static TreeNode Create(DumpNode dump)
        {
            var node = new TreeNode(dump.Text) { Tag = dump };
            if (dump.HasChildren)
                node.Nodes.Add(new TreeNode { Tag = Placeholder.Instance });
            return node;
        }

        private static List<TreeNode> AddPage(TreeNodeCollection nodes, DumpNode parent, int start)
        {
            var page = parent.Children(start, DumpNode.PageSize);
            var items = new List<TreeNode>(page.Count + 1);
            foreach (var child in page)
                items.Add(Create(child));
            var next = start + page.Count;
            if (next < parent.Count)
            {
                var left = (parent.Count - next).ToString("N0", CultureInfo.InvariantCulture);
                items.Add(new TreeNode($"... {left} more (double-click to show)") { Tag = new More { Parent = parent, Next = next } });
            }
            nodes.AddRange(items.ToArray());
            return items;
        }
    }
}
