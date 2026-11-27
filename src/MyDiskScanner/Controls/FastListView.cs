using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace MyDiskScanner.Controls;

/// <summary>
/// ListView dont le pair d'accessibilité n'énumère que les lignes visibles.
/// Le pair standard crée un objet par élément de la liste (des centaines de milliers)
/// à chaque mise en page dès qu'un client UI Automation écoute — ce qui rend le défilement
/// très lent sur les gros dossiers.
/// </summary>
public sealed class FastListView : ListView
{
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
