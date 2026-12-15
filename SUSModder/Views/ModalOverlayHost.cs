using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Threading;

namespace SUSModder.Views
{
    /// <summary>
    /// SUS-50: warstwa nakładki w oknie głównym, w której <see cref="ModalDialog"/> pokazuje się zamiast osobnego okna.
    /// Wygląd i wejście jak panel sukcesu instalacji: półprzezroczyste tło (tool-modal-overlay) blokuje okno pod spodem,
    /// karta E6 (modal-card) na środku, fade-in-panel. Widoczny jest tylko dialog z wierzchu; Enter/Escape obsługują
    /// przyciski IsDefault/IsCancel (nasłuchują na oknie, więc odłączamy karty spod wierzchu).
    ///
    /// Kolejka: nowy dialog modalny (ShowDialog) czeka, aż zamknie się otwarty modalny. Bez czekania wchodzą
    /// dialogi zagnieżdżone (właścicielem jest dialog z nakładki) i okna postępu (Show): kod czekający na nie
    /// trzyma otwarty dialog pod spodem, więc kolejka by go zakleszczyła.
    /// </summary>
    public sealed class ModalOverlayHost : Panel
    {
        private const string DialogStylesUri = "avares://SUSModder/Styles/ModalDialogStyle.axaml";

        private static readonly ConditionalWeakTable<TopLevel, ModalOverlayHost> Hosts = new();

        private sealed record Entry(ModalDialog Dialog, Panel Layer, Border Card, bool Modal, TaskCompletionSource<object?> Done);

        private readonly List<Entry> _shown = new();
        private readonly List<Entry> _pending = new();
        private TopLevel? _topLevel;

        public ModalOverlayHost()
        {
            IsVisible = false;
            // Animacje są tu tylko z fade-in-panel; z tych stylów potrzebne są karty changeloga i wiersze podsumowania.
            Styles.Add(new StyleInclude(new Uri(DialogStylesUri)) { Source = new Uri(DialogStylesUri) });
        }

        /// <summary>Jest otwarty (albo czeka w kolejce) co najmniej jeden dialog.</summary>
        public bool HasDialogs => _shown.Count > 0 || _pending.Count > 0;

        /// <summary>Dialog na wierzchu (ten, który widzi użytkownik).</summary>
        public ModalDialog? TopDialog => _shown.Count > 0 ? _shown[^1].Dialog : null;

        /// <summary>Nakładka okna <paramref name="owner"/>, jeśli okno ją ma i jest widoczne.</summary>
        internal static ModalOverlayHost? For(Window owner) =>
            owner.IsVisible && Hosts.TryGetValue(owner, out var host) ? host : null;

        internal Task<object?> Open(ModalDialog dialog, Control content, bool modal, bool nested)
        {
            var card = new Border
            {
                Child = content,
                DataContext = dialog.DataContext,
                Width = dialog.Width,
                Height = dialog.Height,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Focusable = true
            };
            card.Classes.Add("modal-card");

            var scrim = new Border { Child = card };
            scrim.Classes.Add("tool-modal-overlay");
            KeyboardNavigation.SetTabNavigation(scrim, KeyboardNavigationMode.Cycle);

            var layer = new Panel { Children = { scrim } };
            layer.Classes.Add("fade-in-panel");

            var entry = new Entry(dialog, layer, card, modal, new TaskCompletionSource<object?>());
            if (nested || !modal || !_shown.Any(e => e.Modal))
                Push(entry);
            else
                _pending.Add(entry);
            return entry.Done.Task;
        }

        internal void Close(ModalDialog dialog, object? result)
        {
            var entry = _shown.LastOrDefault(e => e.Dialog == dialog);
            if (entry != null)
            {
                var wasTop = entry == _shown[^1];
                _shown.Remove(entry);
                Children.Remove(entry.Layer);
                if (wasTop && _shown.Count > 0)
                    Attach(_shown[^1]);
            }
            else
            {
                entry = _pending.FirstOrDefault(e => e.Dialog == dialog);
                if (entry == null)
                    return;
                _pending.Remove(entry);
            }

            if (!_shown.Any(e => e.Modal) && _pending.Count > 0)
            {
                var next = _pending[0];
                _pending.RemoveAt(0);
                Push(next);
            }
            IsVisible = _shown.Count > 0;

            entry.Dialog.OnOverlayClosed();
            entry.Done.TrySetResult(result);
        }

        private void Push(Entry entry)
        {
            if (_shown.Count > 0)
                Children.Remove(_shown[^1].Layer);
            _shown.Add(entry);
            Attach(entry);
            // Jak Opened okna: po pierwszym układzie (np. PromptDialog ustawia wtedy fokus w polu).
            Dispatcher.UIThread.Post(() =>
            {
                if (_shown.Contains(entry))
                    entry.Dialog.OnOverlayOpened();
            }, DispatcherPriority.Loaded);
        }

        private void Attach(Entry entry)
        {
            // Dodana ukryta i pokazana zaraz potem: przejście Opacity z fade-in-panel rusza jak przy panelu sukcesu.
            entry.Layer.IsVisible = false;
            Children.Add(entry.Layer);
            IsVisible = true;
            entry.Layer.IsVisible = true;
            entry.Card.Focus();
        }

        private void CloseAll()
        {
            foreach (var entry in _pending.Concat(Enumerable.Reverse(_shown)).ToList())
                Close(entry.Dialog, null);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _topLevel = TopLevel.GetTopLevel(this);
            if (_topLevel != null)
                Hosts.AddOrUpdate(_topLevel, this);
        }

        // Zamknięcie okna (odpina drzewo) z otwartym dialogiem: czekający dostają wynik jak po zamknięciu krzyżykiem (null).
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_topLevel != null)
                Hosts.Remove(_topLevel);
            _topLevel = null;
            CloseAll();
            base.OnDetachedFromVisualTree(e);
        }
    }
}
