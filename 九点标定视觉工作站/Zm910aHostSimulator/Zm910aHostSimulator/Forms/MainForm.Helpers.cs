using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Zm910aHostSimulator.Forms
{
    public partial class MainForm
    {
        private static readonly Color ColorPrimary = Color.FromArgb(30, 96, 168);
        private static readonly Color ColorSuccess = Color.FromArgb(24, 134, 75);
        private static readonly Color ColorWarning = Color.FromArgb(204, 118, 12);
        private static readonly Color ColorDanger = Color.FromArgb(196, 46, 56);
        private static readonly Color ColorMuted = Color.FromArgb(100, 110, 124);
        private static readonly Color ColorPanelBg = Color.FromArgb(247, 249, 252);
        private static readonly Color ColorHeaderBg = Color.FromArgb(24, 34, 48);

        private static Button CreateActionButton(string text, Color backColor, int width = 170, int height = 34)
        {
            Button btn = new Button
            {
                Text = text,
                Width = width,
                Height = height,
                FlatStyle = FlatStyle.Flat,
                BackColor = backColor,
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 8.75f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Margin = new Padding(4)
            };
            btn.FlatAppearance.BorderSize = 0;
            return btn;
        }

        private static Button CreateSecondaryButton(string text, int width = 140, int height = 32)
        {
            Button btn = new Button
            {
                Text = text,
                Width = width,
                Height = height,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(36, 46, 60),
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular),
                Cursor = Cursors.Hand,
                Margin = new Padding(4)
            };
            btn.FlatAppearance.BorderColor = Color.FromArgb(186, 196, 210);
            btn.FlatAppearance.BorderSize = 1;
            return btn;
        }

        private static Label CreateStatusPill(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Padding = new Padding(8, 4, 8, 4),
                Margin = new Padding(4, 3, 4, 3),
                BackColor = Color.FromArgb(60, 72, 88),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 8.25f, FontStyle.Bold)
            };
        }

        private static void UpdateStatusPill(Label pill, string labelText, bool active, Color activeColor, Color inactiveColor)
        {
            if (pill == null) return;
            pill.Text = labelText;
            pill.BackColor = active ? activeColor : inactiveColor;
        }

        private static GroupBox CreateStyledGroup(string title)
        {
            return new GroupBox
            {
                Text = title,
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(8, 6, 8, 8),
                Margin = new Padding(4, 4, 4, 6),
                Font = new Font("Microsoft YaHei UI", 8.75f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 42, 58),
                BackColor = Color.White
            };
        }

        /// <summary>
        /// 创建自动跟随宿主 GroupBox 宽度换行的 FlowLayoutPanel，彻底杜绝按钮向右溢出裁切。
        /// </summary>
        private static FlowLayoutPanel CreateWrappingFlow(GroupBox hostGroup)
        {
            FlowLayoutPanel flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(0),
                Margin = new Padding(0)
            };

            Action updateWrapWidth = () =>
            {
                int available = Math.Max(320, hostGroup.ClientSize.Width - hostGroup.Padding.Horizontal - 6);
                if (flow.MaximumSize.Width != available)
                {
                    flow.MaximumSize = new Size(available, 0);
                }
            };

            hostGroup.SizeChanged += (s, e) => updateWrapWidth();
            hostGroup.HandleCreated += (s, e) => updateWrapWidth();
            hostGroup.Controls.Add(flow);
            return flow;
        }

        private static Panel CreateScrollableGroupStack(params Control[] topDownGroups)
        {
            Panel host = new Panel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = ColorPanelBg,
                Padding = new Padding(4)
            };

            // Dock=Top 控件按逆序添加可确保视觉从上到下排列，且宽度严格等于容器客户区宽度
            for (int i = topDownGroups.Length - 1; i >= 0; i--)
            {
                topDownGroups[i].Dock = DockStyle.Top;
                host.Controls.Add(topDownGroups[i]);
            }

            return host;
        }

        private static NumericUpDown CreateNumeric(decimal min, decimal max, decimal value, int decimals = 3, decimal increment = 1m, int width = 88)
        {
            NumericUpDown nud = new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                DecimalPlaces = decimals,
                Increment = increment,
                Width = width,
                Font = new Font("Microsoft YaHei UI", 8.75f, FontStyle.Regular),
                Margin = new Padding(3, 4, 8, 4)
            };
            nud.Value = Math.Max(min, Math.Min(max, value));
            return nud;
        }

        private static Label CreateFieldLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 8.75f, FontStyle.Regular),
                ForeColor = Color.FromArgb(55, 65, 81),
                Margin = new Padding(4, 7, 2, 4)
            };
        }

        private static DataGridView CreateStyledGrid()
        {
            DataGridView grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular)
            };
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(236, 241, 248);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(30, 42, 58);
            grid.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
            grid.EnableHeadersVisualStyles = false;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(249, 251, 254);
            return grid;
        }

        private void RunOnUi(Action action)
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(action); } catch { }
            }
            else
            {
                action();
            }
        }

        private void DisplayPreviewImage(string fullPath, string title, string detail)
        {
            RunOnUi(() =>
            {
                _lblPreviewTitle.Text = string.IsNullOrWhiteSpace(title) ? "当前模拟图像预览" : title;
                _lblPreviewMeta.Text = detail ?? string.Empty;

                if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
                {
                    Image old = _picPreview.Image;
                    _picPreview.Image = null;
                    if (old != null) old.Dispose();
                    return;
                }

                try
                {
                    // 通过内存流加载避免锁住磁盘文件，支持同步覆写与重新生成
                    byte[] bytes = File.ReadAllBytes(fullPath);
                    using (MemoryStream ms = new MemoryStream(bytes))
                    using (Image loaded = Image.FromStream(ms))
                    {
                        Bitmap clone = new Bitmap(loaded);
                        Image previous = _picPreview.Image;
                        _picPreview.Image = clone;
                        if (previous != null) previous.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    _lblPreviewMeta.Text = "图像加载失败: " + ex.Message;
                }
            });
        }
    }
}
