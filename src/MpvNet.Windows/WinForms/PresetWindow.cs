using System.Globalization;
using System.Drawing;
using System.Windows.Forms;
using MpvNet.Windows.WPF;

namespace MpvNet.Windows.WinForms;

/// <summary>
/// 画面预设编辑器（任务书 §9.7）。
/// 支持：编辑预设参数、添加/删除、调整切换顺序（上移/下移）、恢复默认、保存。
/// 预设不含手动旋转——旋转由 Alt+K 独立继承管理。
/// </summary>
public class PresetWindow : Form
{
    readonly DataGridView _grid = new();
    readonly Button _add = new() { Text = "添加" };
    readonly Button _delete = new() { Text = "删除" };
    readonly Button _up = new() { Text = "上移" };
    readonly Button _down = new() { Text = "下移" };
    readonly Button _restore = new() { Text = "恢复默认" };
    readonly Button _save = new() { Text = "保存" };
    readonly Button _cancel = new() { Text = "取消" };

    public PresetWindow()
    {
        Text = "画面预设";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(620, 380);

        _grid.Dock = DockStyle.Top;
        _grid.Height = 260;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.RowHeadersVisible = false;
        _grid.AutoGenerateColumns = false;

        AddTextColumn("名称", nameof(ViewPreset.Name), 180);
        AddNumberColumn("整体缩放 (video-zoom)", nameof(ViewPreset.Zoom), 110);
        AddNumberColumn("宽度拉伸", nameof(ViewPreset.ScaleX), 90);
        AddNumberColumn("高度拉伸", nameof(ViewPreset.ScaleY), 90);
        AddNumberColumn("X 偏移", nameof(ViewPreset.PanX), 70);
        AddNumberColumn("Y 偏移", nameof(ViewPreset.PanY), 70);

        LoadPresets();

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 44,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(6, 8, 6, 6),
        };

        foreach (Control button in new Control[] { _add, _delete, _up, _down, _restore })
        {
            button.AutoSize = true;
            button.Margin = new Padding(3, 0, 3, 0);
            buttons.Controls.Add(button);
        }

        var spacer = new Label { AutoSize = true, Text = "    " };
        buttons.Controls.Add(spacer);

        foreach (Control button in new Control[] { _save, _cancel })
        {
            button.AutoSize = true;
            button.Margin = new Padding(3, 0, 3, 0);
            buttons.Controls.Add(button);
        }

        _add.Click += (sender, e) =>
            _grid.Rows.Add("新预设", 0, 1, 1, 0, 0);

        _delete.Click += (sender, e) =>
        {
            if (_grid.CurrentRow != null)
                _grid.Rows.Remove(_grid.CurrentRow);
        };

        _up.Click += (sender, e) => MoveRow(-1);
        _down.Click += (sender, e) => MoveRow(1);

        _restore.Click += (sender, e) =>
        {
            _grid.Rows.Clear();
            LoadPresets(DefaultViewPresets.Create());
        };

        _save.Click += (sender, e) => Save();
        _cancel.Click += (sender, e) => { DialogResult = DialogResult.Cancel; Close(); };

        AcceptButton = _save;
        CancelButton = _cancel;

        Controls.Add(_grid);
        Controls.Add(buttons);
    }

    void AddTextColumn(string header, string property, int width)
    {
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = header,
            DataPropertyName = property,
            Width = width,
        });
    }

    void AddNumberColumn(string header, string property, int width)
    {
        var column = new DataGridViewTextBoxColumn
        {
            HeaderText = header,
            DataPropertyName = property,
            Width = width,
        };

        _grid.Columns.Add(column);
    }

    void LoadPresets(List<ViewPreset>? presets = null)
    {
        _grid.Rows.Clear();

        foreach (ViewPreset preset in presets ?? App.ViewPresets)
        {
            _grid.Rows.Add(
                preset.Name,
                preset.Zoom.ToString("0.####", CultureInfo.InvariantCulture),
                preset.ScaleX.ToString("0.####", CultureInfo.InvariantCulture),
                preset.ScaleY.ToString("0.####", CultureInfo.InvariantCulture),
                preset.PanX.ToString("0.####", CultureInfo.InvariantCulture),
                preset.PanY.ToString("0.####", CultureInfo.InvariantCulture));
        }
    }

    void MoveRow(int direction)
    {
        int index = _grid.CurrentRow?.Index ?? -1;
        int target = index + direction;

        if (index < 0 || target < 0 || target >= _grid.Rows.Count)
            return;

        object[] values = new object[_grid.Columns.Count];

        for (int i = 0; i < _grid.Columns.Count; i++)
            values[i] = _grid.Rows[index].Cells[i].Value;

        _grid.Rows[index].Cells.Cast<DataGridViewCell>().ToList()
            .ForEach(cell => cell.Value = _grid.Rows[target].Cells[cell.ColumnIndex].Value);

        for (int i = 0; i < _grid.Columns.Count; i++)
            _grid.Rows[target].Cells[i].Value = values[i];

        _grid.ClearSelection();
        _grid.Rows[target].Selected = true;
    }

    void Save()
    {
        var presets = new List<ViewPreset>();

        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.IsNewRow)
                continue;

            var preset = new ViewPreset
            {
                Name = row.Cells[0].Value?.ToString() ?? "",
                Zoom = ParseDouble(row.Cells[1].Value),
                ScaleX = ParseDouble(row.Cells[2].Value, 1),
                ScaleY = ParseDouble(row.Cells[3].Value, 1),
                PanX = ParseDouble(row.Cells[4].Value),
                PanY = ParseDouble(row.Cells[5].Value),
            };

            presets.Add(preset);
        }

        if (presets.Count == 0)
        {
            Msg.ShowWarning("预设表不能为空。");
            return;
        }

        App.Settings.ViewPresets = presets;
        App.SaveSettings();
        Player.VideoView.CurrentPresetIndex = -1;
        DialogResult = DialogResult.OK;
        Close();
    }

    static double ParseDouble(object? value, double fallback = 0)
    {
        string text = value?.ToString()?.Trim() ?? "";

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture,
            out double result) ? result : fallback;
    }
}
