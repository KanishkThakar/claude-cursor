// Test window for claude-control. The orange square is custom-drawn, so UI Automation can't click it.
using System;
using System.Drawing;
using System.Windows.Forms;

static class T
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread]
    static void Main(string[] a)
    {
        SetProcessDPIAware();
        string name = a[0]; int x = int.Parse(a[1]), y = int.Parse(a[2]);
        var f = new Form { Text = name, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(x, y, 500, 420), BackColor = Color.White };
        var status = new Label { Name = "status", Text = "idle", Bounds = new Rectangle(10, 10, 460, 24) };
        var btn = new Button { Name = "btn", Text = "Save", Bounds = new Rectangle(10, 40, 100, 30) };
        var box = new TextBox { Name = "box", AccessibleName = "Notes", Bounds = new Rectangle(130, 42, 330, 24) };
        var sq = new Panel { Name = "sq", BackColor = Color.FromArgb(255, 128, 0), Bounds = new Rectangle(10, 90, 200, 120) };
        var list = new ListBox { Name = "list", Bounds = new Rectangle(230, 90, 230, 120) };
        for (int i = 0; i < 100; i++) list.Items.Add("row " + i);
        int wheel = 0;
        btn.Click += delegate { status.Text = "saved"; };
        sq.MouseDown += delegate(object s, MouseEventArgs e) { status.Text = e.Button + " square " + e.X + "," + e.Y; };
        sq.DoubleClick += delegate { status.Text = "double square"; };
        box.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { status.Text = "enter"; e.SuppressKeyPress = true; } };
        f.MouseWheel += delegate(object s, MouseEventArgs e) { wheel += e.Delta; };
        f.Controls.AddRange(new Control[] { status, btn, box, sq, list });
        Application.Run(f);
    }
}
