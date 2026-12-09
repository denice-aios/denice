// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Serialization;
using Denice.Abstractions.Contracts;
using Denice.Engine.Diagnostics;

namespace Denice.Engine.Messages;

/// <summary>
/// The JSON contracts of the core↔screen channel, generated at build time: the envelope and every message body. One set
/// of strict rules for all of them: camelCase names; a field that is null is left out, so a field that can be null is
/// optional (its constructor parameter defaults to null, which <see cref="MessageType"/> checks when a message is
/// declared); a required field (a constructor parameter with no default) must be present; a field that is not nullable
/// must not be null; a field the type does not declare is refused; an enum is its one wire name, never a number. A new
/// message's body and reply types are added here.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false,
    Converters = [typeof(StrictEnumConverter<MessageKind>), typeof(StrictEnumConverter<MessageSide>), typeof(StrictEnumConverter<DiagnosticsCard>), typeof(StrictEnumConverter<LogoBrand>), typeof(StrictEnumConverter<StepState>)])]
[JsonSerializable(typeof(Envelope))]
[JsonSerializable(typeof(Empty))]
[JsonSerializable(typeof(MessageSide))]
[JsonSerializable(typeof(MessageKind))]
[JsonSerializable(typeof(DiagnosticsFacts))]
[JsonSerializable(typeof(DiagnosticsRun))]
[JsonSerializable(typeof(DiagnosticsView))]
[JsonSerializable(typeof(ShownCard))]
internal sealed partial class ScreenJson : JsonSerializerContext;
