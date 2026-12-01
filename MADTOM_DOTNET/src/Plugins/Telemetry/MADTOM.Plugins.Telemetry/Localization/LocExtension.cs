using System;
using Avalonia;
using Avalonia.Markup.Xaml;

namespace MadTOM.Localization;

public sealed class LocExtension : MarkupExtension
{
    public string Key { get; set; }

    public LocExtension(string key)
    {
        Key = key;
    }

    public override object ProvideValue(IServiceProvider serviceProvider)
        => ObserveTranslation().ToBinding();

    internal IObservable<string> ObserveTranslation()
        => new Translation(LexiconService.Instance, Key);

    private sealed class Translation(LexiconService lexicon, string key) : IObservable<string>
    {
        public IDisposable Subscribe(IObserver<string> observer)
        {
            void Update(object? sender, string pack) => observer.OnNext(lexicon[key]);

            lexicon.LexiconChanged += Update;
            observer.OnNext(lexicon[key]);
            return new Subscription(lexicon, Update);
        }
    }

    private sealed class Subscription(LexiconService lexicon, EventHandler<string> update) : IDisposable
    {
        public void Dispose() => lexicon.LexiconChanged -= update;
    }
}
