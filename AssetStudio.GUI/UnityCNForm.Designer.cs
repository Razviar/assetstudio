namespace AssetStudio.GUI
{
    partial class UnityCNForm
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            this.specifyUnityCNList = new System.Windows.Forms.DataGridView();
            this.NameField = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.KeyField = new System.Windows.Forms.DataGridViewTextBoxColumn();
            this.bottomPanel = new System.Windows.Forms.Panel();
            this.hintLabel = new System.Windows.Forms.Label();
            this.useKeyButton = new System.Windows.Forms.Button();
            this.cancelButton = new System.Windows.Forms.Button();
            ((System.ComponentModel.ISupportInitialize)(this.specifyUnityCNList)).BeginInit();
            this.bottomPanel.SuspendLayout();
            this.SuspendLayout();
            // 
            // specifyUnityCNList
            // 
            this.specifyUnityCNList.AllowUserToResizeColumns = false;
            this.specifyUnityCNList.AllowUserToResizeRows = false;
            this.specifyUnityCNList.ClipboardCopyMode = System.Windows.Forms.DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
            this.specifyUnityCNList.ColumnHeadersHeightSizeMode = System.Windows.Forms.DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            this.specifyUnityCNList.Columns.AddRange(new System.Windows.Forms.DataGridViewColumn[] {
            this.NameField,
            this.KeyField});
            this.specifyUnityCNList.Dock = System.Windows.Forms.DockStyle.Fill;
            this.specifyUnityCNList.Location = new System.Drawing.Point(0, 0);
            this.specifyUnityCNList.MultiSelect = false;
            this.specifyUnityCNList.Name = "specifyUnityCNList";
            this.specifyUnityCNList.RowHeadersWidthSizeMode = System.Windows.Forms.DataGridViewRowHeadersWidthSizeMode.DisableResizing;
            this.specifyUnityCNList.RowTemplate.Height = 25;
            this.specifyUnityCNList.Size = new System.Drawing.Size(408, 204);
            this.specifyUnityCNList.TabIndex = 0;
            this.specifyUnityCNList.CellDoubleClick += new System.Windows.Forms.DataGridViewCellEventHandler(this.specifyUnityCNList_CellDoubleClick);
            // 
            // NameField
            // 
            this.NameField.HeaderText = "Name";
            this.NameField.Name = "NameField";
            this.NameField.Width = 140;
            // 
            // KeyField
            // 
            this.KeyField.AutoSizeMode = System.Windows.Forms.DataGridViewAutoSizeColumnMode.Fill;
            this.KeyField.HeaderText = "Key";
            this.KeyField.Name = "KeyField";
            // 
            // bottomPanel
            // 
            this.bottomPanel.Controls.Add(this.hintLabel);
            this.bottomPanel.Controls.Add(this.useKeyButton);
            this.bottomPanel.Controls.Add(this.cancelButton);
            this.bottomPanel.Dock = System.Windows.Forms.DockStyle.Bottom;
            this.bottomPanel.Location = new System.Drawing.Point(0, 204);
            this.bottomPanel.Name = "bottomPanel";
            this.bottomPanel.Size = new System.Drawing.Size(408, 72);
            this.bottomPanel.TabIndex = 1;
            // 
            // hintLabel
            // 
            this.hintLabel.Anchor = ((System.Windows.Forms.AnchorStyles)(((System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left)
            | System.Windows.Forms.AnchorStyles.Right)));
            this.hintLabel.Location = new System.Drawing.Point(8, 6);
            this.hintLabel.Name = "hintLabel";
            this.hintLabel.Size = new System.Drawing.Size(392, 28);
            this.hintLabel.TabIndex = 0;
            this.hintLabel.Tag = "muted";
            this.hintLabel.Text = "Double-click a key, or select it and click Use key. To add a key, type in the empty last row; F2 edits the selected cell.";
            // 
            // useKeyButton
            // 
            this.useKeyButton.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Right)));
            this.useKeyButton.Location = new System.Drawing.Point(218, 38);
            this.useKeyButton.Name = "useKeyButton";
            this.useKeyButton.Size = new System.Drawing.Size(88, 26);
            this.useKeyButton.TabIndex = 1;
            this.useKeyButton.Text = "Use key";
            this.useKeyButton.UseVisualStyleBackColor = true;
            this.useKeyButton.Click += new System.EventHandler(this.useKeyButton_Click);
            // 
            // cancelButton
            // 
            this.cancelButton.Anchor = ((System.Windows.Forms.AnchorStyles)((System.Windows.Forms.AnchorStyles.Bottom | System.Windows.Forms.AnchorStyles.Right)));
            this.cancelButton.Location = new System.Drawing.Point(312, 38);
            this.cancelButton.Name = "cancelButton";
            this.cancelButton.Size = new System.Drawing.Size(88, 26);
            this.cancelButton.TabIndex = 2;
            this.cancelButton.Text = "Cancel";
            this.cancelButton.UseVisualStyleBackColor = true;
            this.cancelButton.Click += new System.EventHandler(this.cancelButton_Click);
            // 
            // UnityCNForm
            // 
            this.AutoScaleDimensions = new System.Drawing.SizeF(6F, 13F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
            this.AcceptButton = this.useKeyButton;
            this.ClientSize = new System.Drawing.Size(408, 276);
            this.Controls.Add(this.specifyUnityCNList);
            this.Controls.Add(this.bottomPanel);
            this.FormBorderStyle = System.Windows.Forms.FormBorderStyle.Fixed3D;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.Name = "UnityCNForm";
            this.ShowIcon = false;
            this.ShowInTaskbar = false;
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterParent;
            this.Text = "UnityCN keys";
            this.TopMost = true;
            ((System.ComponentModel.ISupportInitialize)(this.specifyUnityCNList)).EndInit();
            this.bottomPanel.ResumeLayout(false);
            this.ResumeLayout(false);

        }

        #endregion

        private System.Windows.Forms.DataGridView specifyUnityCNList;
        private System.Windows.Forms.DataGridViewTextBoxColumn NameField;
        private System.Windows.Forms.DataGridViewTextBoxColumn KeyField;
        private System.Windows.Forms.Panel bottomPanel;
        private System.Windows.Forms.Label hintLabel;
        private System.Windows.Forms.Button useKeyButton;
        private System.Windows.Forms.Button cancelButton;
    }
}