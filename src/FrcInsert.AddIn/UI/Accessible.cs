using System;
using System.Drawing;
using System.Windows.Forms;

namespace FrcInsert.UI
{
    /// <summary>
    /// What the hand-drawn controls tell Windows about themselves, so screen readers can read them and automation can press
    /// them (UI Automation's Invoke) without the mouse and with SOLIDWORKS in the background.
    /// </summary>
    class ControlAccessible : Control.ControlAccessibleObject
    {
        readonly AccessibleRole _role;
        readonly string _verb;
        readonly Action _press;

        public ControlAccessible(Control owner, AccessibleRole role, string verb = null, Action press = null) : base(owner)
        {
            _role = role; _verb = verb; _press = press;
        }

        public Func<AccessibleStates> MoreState;
        public Func<string> ReadValue;
        public Action<string> WriteValue;

        public override AccessibleRole Role => _role;
        public override string DefaultAction => _verb;
        public override AccessibleStates State => base.State | (MoreState?.Invoke() ?? AccessibleStates.None);

        public override string Value
        {
            get => ReadValue != null ? ReadValue() : base.Value;
            set { if (WriteValue != null && Owner.Enabled) Later(Owner, () => WriteValue(value)); }
        }

        public override void DoDefaultAction()
        {
            if (_press != null && Owner.Enabled) Later(Owner, _press);
        }

        /// <summary>
        /// Runs after the automation call has returned: an insert can take a minute, or open a dialog, and the caller
        /// would be stuck until then.
        /// </summary>
        public static void Later(Control c, Action action)
        {
            if (c.IsHandleCreated && !c.IsDisposed) c.BeginInvoke(action);
        }
    }

    /// <summary>A part of a hand-drawn control that can be pressed: a tab, a list row, a row's Insert button.</summary>
    class ItemAccessible : AccessibleObject
    {
        readonly Control _owner;
        readonly AccessibleObject _parent;
        readonly int _index;
        public AccessibleRole ItemRole;
        public string Verb;
        public Action Press;
        public Func<Rectangle> Area;                       // in the control's own coordinates
        public Func<AccessibleStates> MoreState;
        public ItemAccessible[] Items = new ItemAccessible[0];

        public ItemAccessible(Control owner, AccessibleObject parent, int index, string name)
        {
            _owner = owner; _parent = parent; _index = index; Name = name;
        }

        public override string Name { get; set; }
        public override AccessibleObject Parent => _parent;
        public override AccessibleRole Role => ItemRole;
        public override string DefaultAction => Verb;
        public override Rectangle Bounds => _owner.RectangleToScreen(Area());
        public override int GetChildCount() => Items.Length;
        public override AccessibleObject GetChild(int index) => index >= 0 && index < Items.Length ? Items[index] : null;
        public override void DoDefaultAction() { if (Press != null && _owner.Enabled) ControlAccessible.Later(_owner, Press); }

        public override AccessibleStates State =>
            (_owner.ClientRectangle.IntersectsWith(Area()) ? AccessibleStates.None : AccessibleStates.Offscreen | AccessibleStates.Invisible)
            | (MoreState?.Invoke() ?? AccessibleStates.None);

        public override AccessibleObject HitTest(int x, int y)
        {
            foreach (var i in Items) if (i.Bounds.Contains(x, y)) return i;
            return Bounds.Contains(x, y) ? this : null;
        }

        public override AccessibleObject Navigate(AccessibleNavigation direction)
        {
            switch (direction)
            {
                case AccessibleNavigation.FirstChild: return GetChild(0);
                case AccessibleNavigation.LastChild: return GetChild(Items.Length - 1);
                case AccessibleNavigation.Next: case AccessibleNavigation.Down: return _parent.GetChild(_index + 1);
                case AccessibleNavigation.Previous: case AccessibleNavigation.Up: return _index > 0 ? _parent.GetChild(_index - 1) : null;
                default: return null;
            }
        }
    }

    /// <summary>A hand-drawn control made of such items (tabs, the parts list).</summary>
    sealed class ListAccessible : Control.ControlAccessibleObject
    {
        readonly AccessibleRole _role;
        readonly Func<int> _count;
        readonly Func<AccessibleObject, int, ItemAccessible> _make;
        readonly Func<Point, int> _at;                     // control coordinates -> item, -1 for none

        public ListAccessible(Control owner, AccessibleRole role, Func<int> count, Func<AccessibleObject, int, ItemAccessible> make, Func<Point, int> at) : base(owner)
        {
            _role = role; _count = count; _make = make; _at = at;
        }

        public override AccessibleRole Role => _role;
        public override int GetChildCount() => _count();
        public override AccessibleObject GetChild(int index) => index >= 0 && index < _count() ? _make(this, index) : null;

        public override AccessibleObject HitTest(int x, int y)
        {
            var p = Owner.PointToClient(new Point(x, y));
            if (!Owner.ClientRectangle.Contains(p)) return null;
            return GetChild(_at(p))?.HitTest(x, y) ?? this;
        }

        public override AccessibleObject Navigate(AccessibleNavigation direction)
        {
            if (direction == AccessibleNavigation.FirstChild) return GetChild(0);
            if (direction == AccessibleNavigation.LastChild) return GetChild(_count() - 1);
            return base.Navigate(direction);
        }
    }

    static class Tips
    {
        /// <summary>A tooltip that also names an icon button for screen readers and automation.</summary>
        public static void Name(this ToolTip tips, Control c, string text)
        {
            tips.SetToolTip(c, text);
            if (c is GlyphButton) c.AccessibleName = text;
        }
    }
}
