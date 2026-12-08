using System;
using System.Windows.Forms;
using System.Collections.Generic;
using AssetStudio;
using System.Linq;

namespace AssetStudio.GUI
{
    public partial class UnityCNForm : Form
    {
        public UnityCNForm()
        {
            InitializeComponent();
            Theming.Theme.Apply(this);

            var keys = UnityCNManager.GetEntries();

            for (int i = 0; i < keys.Length; i++)
            {
                var key = keys[i];
                var rowIdx = specifyUnityCNList.Rows.Add();

                specifyUnityCNList.Rows[rowIdx].Cells["NameField"].Value = key.Name;
                specifyUnityCNList.Rows[rowIdx].Cells["KeyField"].Value = key.Key;
            }

            var index = Properties.Settings.Default.selectedUnityCNKey;
            if (index >= specifyUnityCNList.RowCount)
            {
                index = 0;
            }
            specifyUnityCNList.CurrentCell = specifyUnityCNList.Rows[index].Cells[0];
        }

        // A key used to be picked only by double-clicking its row header, which the theme hides since 2.7.0 (issue #40).
        // Now a double-click anywhere on a key's row picks it (row header included, if shown), and so does Use key.
        // F2 or typing still edits a cell, and the empty last row is for adding a key.
        private void specifyUnityCNList_CellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex >= 0)
            {
                var rowIndex = e.RowIndex;
                // Once the grid is done with the click, which can put the cell in edit mode
                BeginInvoke(new Action(() => UseKey(rowIndex)));
            }
        }

        private void useKeyButton_Click(object sender, EventArgs e)
        {
            UseKey(specifyUnityCNList.CurrentCell?.RowIndex ?? -1);
        }

        private void cancelButton_Click(object sender, EventArgs e)
        {
            Close();
        }

        private void UseKey(int rowIndex)
        {
            // The empty row for a new key holds nothing to use yet: a double-click there edits it
            if (IsDisposed || rowIndex < 0 || rowIndex >= specifyUnityCNList.RowCount || specifyUnityCNList.Rows[rowIndex].IsNewRow)
            {
                return;
            }

            // Keep what is being typed in a cell, then make the picked row the current one
            specifyUnityCNList.EndEdit();
            if (specifyUnityCNList.CurrentCell?.RowIndex != rowIndex)
            {
                specifyUnityCNList.CurrentCell = specifyUnityCNList.Rows[rowIndex].Cells[0];
            }

            var keys = new List<UnityCN.Entry>();
            for (int i = specifyUnityCNList.Rows.Count - 1; i >= 0; i--)
            {
                var row = specifyUnityCNList.Rows[i];
                var name = row.Cells["NameField"].Value as string;
                var key = row.Cells["KeyField"].Value as string;

                if (!(string.IsNullOrEmpty(name) || string.IsNullOrEmpty(key)))
                {
                    var unityCN = new UnityCN.Entry(name, key);

                    if (unityCN.Validate())
                    {
                        keys.Add(unityCN);
                        continue;
                    }
                }

                if (specifyUnityCNList.CurrentCell.RowIndex == row.Index)
                {
                    var previousRow = specifyUnityCNList.Rows.Cast<DataGridViewRow>().ElementAtOrDefault(i - 1);
                    if (previousRow != null)
                    {
                        specifyUnityCNList.CurrentCell = previousRow.Cells[0];
                    }
                }
                if (i != specifyUnityCNList.RowCount - 1)
                {
                    specifyUnityCNList.Rows.RemoveAt(i);
                }
            }
            UnityCNManager.SaveEntries(keys.Reverse<UnityCN.Entry>().ToList());

            if (Studio.Game.Type.IsUnityCN())
            {
                UnityCNManager.SetKey(specifyUnityCNList.CurrentRow.Index);
            }

            Properties.Settings.Default.selectedUnityCNKey = specifyUnityCNList.CurrentRow.Index;
            Properties.Settings.Default.Save();

            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
