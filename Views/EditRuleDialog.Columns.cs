namespace MihomoLauncher.Views
{
    // «Имя» takes the room «Что открывается» does not need (GridColumnFit, 2026-12-01).
    public partial class EditRuleDialog
    {
        private void SetupNameColumnFit()
        {
            GridColumnFit.Attach(ItemsGrid, ColName, o =>
            {
                var r = o as ItemRow;
                if (r == null) return 0;
                if (r.IsTemplate) return GridColumnFit.Text(ItemsGrid, r.ClashRuleUrl) + GridColumnFit.CellExtra;
                // A site: its box (padding 6 + 6, line 1 + 1) and the ↗ button (20 + 4).
                if (r.IsSite) return GridColumnFit.Text(ItemsGrid, string.IsNullOrEmpty(r.Url) ? "example.com" : r.Url)
                                     + 14 + 24 + 4 + GridColumnFit.CellExtra;
                return GridColumnFit.Text(ItemsGrid, r.ProgOneLine) + GridColumnFit.CellExtra;
            });
        }
    }
}
