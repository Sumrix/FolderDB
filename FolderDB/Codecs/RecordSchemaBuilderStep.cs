using System;
using System.Diagnostics.CodeAnalysis;

namespace FolderDB.Codecs;

internal sealed class RecordSchemaBuilderStep<TFrom, TCurrent>
    : IRecordDecoderRegistryContributor<TCurrent>, IRecordSchemaBuilder<TCurrent>
    where TFrom : class
    where TCurrent : class
{
    private readonly Func<TFrom, TCurrent>? _upgradeFunction;
    private readonly IRecordDecoderRegistryContributor<TFrom>? _previousNode;
    private readonly IRecordFormat<TCurrent>? _format;
    private readonly int? _version;

    internal RecordSchemaBuilderStep(
        int? version,
        Func<TFrom, TCurrent>? upgradeFunction,
        IRecordDecoderRegistryContributor<TFrom>? previousNode,
        IRecordFormat<TCurrent>? format)
    {
        _version = version;
        _format = format;
        _upgradeFunction = upgradeFunction;
        _previousNode = previousNode;
    }

    [RequiresUnreferencedCode(RecordSchema.ReflectionMessage)]
    [RequiresDynamicCode(RecordSchema.ReflectionMessage)]
    public IRecordSchemaBuilder<TNext> UpgradeTo<TNext>(
        int version,
        Func<TCurrent, TNext> upgrade)
        where TNext : class
    {
        return CreateNext(version, upgrade, null);
    }

    public IRecordSchemaBuilder<TNext> UpgradeTo<TNext>(
        int version,
        Func<TCurrent, TNext> upgrade,
        IRecordFormat<TNext> format)
        where TNext : class
    {
        ArgumentNullException.ThrowIfNull(format);
        return CreateNext(version, upgrade, format);
    }

    private RecordSchemaBuilderStep<TCurrent, TNext> CreateNext<TNext>(
        int version,
        Func<TCurrent, TNext> upgrade,
        IRecordFormat<TNext>? format)
        where TNext : class
    {
        if (_version != null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(version, _version.Value);
        }
        ArgumentNullException.ThrowIfNull(upgrade);

        return new RecordSchemaBuilderStep<TCurrent, TNext>(version, upgrade, this, format);
    }

    public RecordSchema<TCurrent> Build()
    {
        if (_version == null)
        {
            return new RecordSchema<TCurrent>(_format);
        }
        else
        {
            var decoders = new RecordDecoderRegistry<TCurrent>();
            ((IRecordDecoderRegistryContributor<TCurrent>)this).ContributeTo(decoders, static record => record);

            return new RecordSchema<TCurrent>(decoders, _version.Value, _format);
        }
    }

    void IRecordDecoderRegistryContributor<TCurrent>.ContributeTo<TTarget>(
        RecordDecoderRegistry<TTarget> decoderRegistry,
        Func<TCurrent, TTarget> nextUpgrade)
    {
        var decoder = new RecordDecoder<TCurrent, TTarget>(nextUpgrade, _format);
        if (!decoderRegistry.TryAdd(_version, decoder))
        {
            throw new InvalidOperationException(
                "A decoder for version " + (_version?.ToString() ?? "none") + " has already been registered.");
        }

        if (_upgradeFunction == null || _previousNode == null || _version == null)
        {
            return;
        }

        var upgradeFunction = _upgradeFunction;
        var version = _version.Value;

        _previousNode.ContributeTo<TTarget>(decoderRegistry, record =>
        {
            var current = upgradeFunction(record)
                ?? throw new RecordConversionException(
                    $"Upgrade returned null: expected={version}, type={typeof(TCurrent).Name}.");

            return nextUpgrade(current);
        });
    }
}
