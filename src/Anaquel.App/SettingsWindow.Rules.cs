using System;
using System.IO;
using System.Linq;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Anaquel
{
    /// <summary>Configuración › Reglas: for now one rule, "archivar por fecha" in a folder of one of the bases.</summary>
    internal sealed partial class SettingsWindow
    {
        string _ruleFolder = "";

        void InitRulesTab()
        {
            InitRuleList();
            _ruleFolder = _config.Rules.ArchiveFolder ?? "";
            RuleSubfolderBox.Text = string.IsNullOrWhiteSpace(_config.Rules.ArchiveSubfolder) ? "scraps" : _config.Rules.ArchiveSubfolder;
            ShowRuleFolder();

            RuleChooseButton.Click += (_, __) =>
            {
                var dialog = new Forms.FolderBrowserDialog { Description = "Carpeta (dentro de una de tus bases) bajo la que se archiva", SelectedPath = _ruleFolder };
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                var path = dialog.SelectedPath.TrimEnd((char)92, (char)47);
                if (!InsideABase(path))
                {
                    MessageBox.Show(this, "La carpeta tiene que estar dentro de una de tus bases (o ser una).", "Reglas");
                    return;
                }
                _ruleFolder = path;
                ShowRuleFolder();
            };
            RuleClearButton.Click += (_, __) => { _ruleFolder = ""; ShowRuleFolder(); };
            RuleSubfolderBox.TextChanged += (_, __) => ShowRuleFolder();
        }

        bool InsideABase(string path) => _config.Bases.Any(b => FileOps.IsSameOrInside(path, b));

        string SubfolderText => string.IsNullOrWhiteSpace(RuleSubfolderBox.Text) ? "scraps" : RuleSubfolderBox.Text.Trim();

        void ShowRuleFolder()
        {
            RuleFolderBox.Text = _ruleFolder.Length == 0 ? "(sin elegir: no hay reglas)" : _ruleFolder;
            RulePreviewText.Text = _ruleFolder.Length == 0 ? "" : "Un fichero de enero de 2026 irá a: " + Path.Combine(_ruleFolder, SubfolderText, "2026", "01");
        }

        bool ValidateRules()
        {
            foreach (var rule in _rules.Where(r => r.Enabled))
            {
                var problem = RuleEngine.Problem(rule);
                if (problem == null) continue;
                MessageBox.Show(this, problem, "Reglas");
                Tabs.SelectedItem = RulesTab;
                RulesList.SelectedItem = rule;
                return false;
            }
            var subfolder = SubfolderText;
            if (subfolder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || subfolder.Contains(":"))
            {
                MessageBox.Show(this, "El nombre de la subcarpeta no es válido.", "Reglas");
                Tabs.SelectedItem = RulesTab;
                return false;
            }
            if (_ruleFolder.Length > 0 && !InsideABase(_ruleFolder))
            {
                MessageBox.Show(this, "La carpeta de archivo ya no está dentro de ninguna base.", "Reglas");
                Tabs.SelectedItem = RulesTab;
                return false;
            }
            return true;
        }

        void CommitRules()
        {
            _config.Rules.Items = _rules.Select(CloneRule).ToList();
            _config.Rules.ArchiveFolder = _ruleFolder;
            _config.Rules.ArchiveSubfolder = SubfolderText;
        }
    }
}
