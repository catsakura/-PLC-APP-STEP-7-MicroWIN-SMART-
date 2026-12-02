using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using PlcRegisterTool.Core.Models;
using PlcRegisterTool.Core.Services;
using PlcRegisterTool.Services;
using PlcRegisterTool.ViewModels;

var tests = new (string Name, Action Run)[]
{
    ("address parsing and access mapping", AddressMapping),
    ("address type validation and alignment", AddressValidation),
    ("numeric batch increments", BatchIncrements),
    ("numeric address ordering", NumericOrdering),
    ("overlapping addresses are independent", OverlapAllowed),
    ("signed and unsigned raw-bit comparison", SignedUnsigned),
    ("big-endian values and range checks", CodecRoundTrips),
    ("AIW and I are always read-only", ReadOnlyAreas),
    ("Q is read-only until explicitly enabled", QPermission),
    ("controller refuses protected writes before transport", ControllerBlocksWrites),
    ("configuration survives local JSON round-trip", ConfigurationRoundTrip),
    ("bit writes preserve neighboring bits and read back", BitWriteAndReadback),
    ("unconfirmed writes retain pending edit", UnconfirmedWriteRetainsEdit),
    ("stale rows cannot be written after another row refresh", StaleRowWriteBlocked),
    ("AIW is skipped in batch rather than mapped to digital I", UnsupportedAnalogIsolated),
    ("switching DINT and UDINT keeps raw bit pattern", TypeSwitchPreservesBits),
    ("invalid conversion keeps pending edit and type", InvalidTypeConversion),
    ("invalid imported rights cannot replace configuration", InvalidImportBlocked),
    ("write is cancelled if freshness changes while queued", QueuedWriteCancelled),
    ("batch writes only selected nonempty numeric drafts", BatchSelectionAndEmptyDrafts),
    ("batch with no eligible draft never writes", BatchNoEligibleDraft),
    ("batch rejects protected, bit and invalid values", BatchRejectsInvalidEntries),
    ("batch rejects overlapping and out-of-range addresses", BatchRejectsOverlapsAndRange),
    ("batch stops on unconfirmed readback", BatchStopsOnMismatch),
    ("batch stops after a transport failure", BatchStopsOnTransportFailure),
    ("batch stops if a later draft changes", BatchStopsOnLaterEdit),
    ("batch caps the number of writes", BatchWriteLimit),
    ("batch cancels changed drafts while queued", BatchCancelledWhileQueued),
    ("selected reads touch only checked addresses", SelectedReadSubset),
    ("selected reads reject unsupported AIW", SelectedReadRejectsAnalog),
    ("overlapping and adjacent addresses share bounded read windows", CoalescedReads),
    ("read result is ignored after an address edit", AddressChangedDuringRead),
    ("Wi-Fi subnet candidates are bounded and exclude phone", WifiSubnetScope),
    ("discovery only marks successful S7 handshakes verified", DiscoveryResults),
    ("cancelled discovery never probes", CancelledDiscovery),
    ("discovery limits concurrent connection attempts", BoundedDiscoveryConcurrency),
    ("discovery cancellation stops queued probes", DiscoveryCancellationWhileRunning)
};

var failed = new List<string>();
foreach (var test in tests)
{
    try
    {
        test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failed.Add($"FAIL {test.Name}: {ex.Message}");
        Console.WriteLine(failed[^1]);
    }
}

Console.WriteLine($"{tests.Length - failed.Count}/{tests.Length} tests passed.");
return failed.Count == 0 ? 0 : 1;

static void AddressMapping()
{
    var v = PlcAccessMapper.Map(PlcAddress.Parse("VD8"), PlcDataType.LInt);
    Assert(v.TransportArea == PlcTransportArea.DataBlock && v.DataBlockNumber == 1 && v.ByteOffset == 8 && v.Width == 8,
        "VD must map to DB1 and preserve byte offsets.");
    var m = PlcAccessMapper.Map(PlcAddress.Parse("MB4"), PlcDataType.Byte);
    Assert(m.TransportArea == PlcTransportArea.Memory && m.ByteOffset == 4, "MB must map to M memory.");
    var input = PlcAccessMapper.Map(PlcAddress.Parse("I2.3"), PlcDataType.Bool);
    Assert(input.TransportArea == PlcTransportArea.Input && input.BitOffset == 3 && input.ReadOnly, "I must map to read-only input memory.");
    var output = PlcAccessMapper.Map(PlcAddress.Parse("Q1.2"), PlcDataType.Bool);
    Assert(output.TransportArea == PlcTransportArea.Output && output.BitOffset == 2 && !output.ReadOnly, "Q must map to output memory.");
    Throws<NotSupportedException>(() => PlcAccessMapper.Map(PlcAddress.Parse("AIW6"), PlcDataType.Int));
}

static void AddressValidation()
{
    Assert(!PlcAddress.TryParse("M0.8", out _, out _), "Invalid bit index must fail.");
    Assert(!PlcAddress.TryParse("MW0", out _, out _), "MW is intentionally not enabled in v1.");
    Assert(PlcAddress.Parse("VW1").WidthFor(PlcDataType.UInt) == 2, "Unaligned VW1 is a valid overlapping view.");
    Assert(PlcAddress.Parse("VD539").WidthFor(PlcDataType.DInt) == 4, "Unaligned VD539 is valid for a 32-bit view.");
    Throws<ArgumentException>(() => PlcAddress.Parse("AIW1").WidthFor(PlcDataType.UInt));
    Throws<ArgumentException>(() => PlcAddress.Parse("VD4").WidthFor(PlcDataType.LInt));
    Throws<ArgumentException>(() => PlcAddress.Parse("AIW0").WidthFor(PlcDataType.UDInt));
    Throws<ArgumentOutOfRangeException>(() => RegisterDefinition.Create("overflow", "VD102400", PlcDataType.DInt));
}

static void BatchIncrements()
{
    Assert(PlcAddressRules.Generate("V0.6", PlcDataType.Bool, 5).SequenceEqual(new[] { "V0.6", "V0.7", "V1.0", "V1.1", "V1.2" }), "Bit carry is wrong.");
    Assert(PlcAddressRules.Generate("VB0", PlcDataType.Byte, 3).SequenceEqual(new[] { "VB0", "VB1", "VB2" }), "VB stride is wrong.");
    Assert(PlcAddressRules.Generate("VW0", PlcDataType.UInt, 3).SequenceEqual(new[] { "VW0", "VW2", "VW4" }), "VW stride is wrong.");
    Assert(PlcAddressRules.Generate("VD0", PlcDataType.DInt, 3).SequenceEqual(new[] { "VD0", "VD4", "VD8" }), "VD stride is wrong.");
    Assert(PlcAddressRules.Generate("VD0", PlcDataType.LInt, 3).SequenceEqual(new[] { "VD0", "VD8", "VD16" }), "LINT stride must be 8 bytes.");
    Assert(PlcAddressRules.Generate("AIW0", PlcDataType.Int, 3).SequenceEqual(new[] { "AIW0", "AIW2", "AIW4" }), "AIW stride is wrong.");
    Assert(PlcAddressRules.Generate("Q0.7", PlcDataType.Bool, 2).SequenceEqual(new[] { "Q0.7", "Q1.0" }), "Q bit carry is wrong.");
    Throws<ArgumentOutOfRangeException>(() => PlcAddressRules.Generate("I72.7", PlcDataType.Bool, 2));
    Throws<ArgumentOutOfRangeException>(() => PlcAddressRules.Generate("AIW530", PlcDataType.Int, 2));
}

static void NumericOrdering()
{
    var registers = new[]
    {
        RegisterDefinition.Create("ten", "VW10", PlcDataType.UInt),
        RegisterDefinition.Create("two", "VW2", PlcDataType.UInt),
        RegisterDefinition.Create("four", "VW4", PlcDataType.UInt)
    };
    Assert(PlcAddressRules.SortByAddress(registers).Select(x => x.Address).SequenceEqual(new[] { "VW2", "VW4", "VW10" }),
        "Address sorting must be numeric, not lexicographic.");
}

static void OverlapAllowed()
{
    var bit = RegisterDefinition.Create("bit", "V0.0", PlcDataType.Bool);
    var word = RegisterDefinition.Create("word", "VW0", PlcDataType.UInt);
    Assert(!PlcAddressRules.HasExactDuplicate(new[] { bit }, word), "V0.0 and VW0 must coexist.");
    var duplicate = RegisterDefinition.Create("duplicate", "VW0", PlcDataType.UInt);
    Assert(PlcAddressRules.HasExactDuplicate(new[] { word }, duplicate), "Identical address/type should be identified as duplicate.");
    Assert(PlcAddressRules.HasExactDuplicate(new[] { word }, duplicate with { Address = "VW00" }),
        "Alternative spelling of one physical address should also be rejected.");
}

static void SignedUnsigned()
{
    var raw = new byte[] { 0xFF, 0xFF, 0xFF, 0xFF };
    Assert(PlcDataCodec.Decode(raw, PlcDataType.DInt) == "-1", "DINT interpretation should be -1.");
    Assert(PlcDataCodec.Decode(raw, PlcDataType.UDInt) == "4294967295", "UDINT interpretation should preserve unsigned value.");
    Assert(PlcDataCodec.FormatSignedUnsignedPair(raw, 4) == "DINT -1  /  UDINT 4294967295", "32-bit pair display failed.");
    var longRaw = new byte[8];
    BinaryPrimitives.WriteUInt64BigEndian(longRaw, ulong.MaxValue);
    Assert(PlcDataCodec.Decode(longRaw, PlcDataType.LInt) == "-1", "LINT interpretation should be -1.");
    Assert(PlcDataCodec.Decode(longRaw, PlcDataType.ULInt) == ulong.MaxValue.ToString(), "ULINT interpretation should preserve raw bits.");
}

static void CodecRoundTrips()
{
    Assert(PlcDataCodec.TryEncode("-1234", PlcDataType.Int, out var intBytes, out _), "INT encoding failed.");
    Assert(intBytes.SequenceEqual(new byte[] { 0xFB, 0x2E }), "S7 words must use big-endian order.");
    Assert(PlcDataCodec.Decode(intBytes, PlcDataType.Int) == "-1234", "INT decode failed.");
    Assert(PlcDataCodec.TryEncode("1.5", PlcDataType.Real, out var realBytes, out _), "REAL encoding failed.");
    Assert(realBytes.SequenceEqual(new byte[] { 0x3F, 0xC0, 0x00, 0x00 }), "REAL should use IEEE-754 big-endian bytes.");
    Assert(!PlcDataCodec.TryEncode("4294967296", PlcDataType.UDInt, out _, out _), "UDINT overflow must be rejected.");
    Assert(!PlcDataCodec.TryEncode("-1", PlcDataType.ULInt, out _, out _), "ULINT negative values must be rejected.");
}

static void ReadOnlyAreas()
{
    var aiw = RegisterDefinition.Create("analog", "AIW0", PlcDataType.Int);
    var input = RegisterDefinition.Create("input", "I0.0", PlcDataType.Bool);
    Assert(!aiw.IsWritable && !input.IsWritable, "AIW and I must be read-only regardless of configuration.");
    Throws<NotSupportedException>(() => PlcAccessMapper.Map(PlcAddress.Parse("AIW0"), aiw.DataType));
    Assert(PlcAccessMapper.Map(PlcAddress.Parse("I0.0"), input.DataType).ReadOnly, "I access must carry read-only marker.");
}

static void QPermission()
{
    var disabled = RegisterDefinition.Create("output", "Q0.0", PlcDataType.Bool);
    var enabled = RegisterDefinition.Create("output", "Q0.0", PlcDataType.Bool, true);
    Assert(!disabled.IsWritable && enabled.IsWritable, "Q is opt-in writable.");
}

static void ControllerBlocksWrites()
{
    using var controller = new PlcController(new NoConnectTransport());
    var settings = new PlcConnectionSettings();
    var aiw = RegisterDefinition.Create("analog", "AIW0", PlcDataType.Int, true);
    var input = RegisterDefinition.Create("input", "I0.0", PlcDataType.Bool, true);
    var q = RegisterDefinition.Create("output", "Q0.0", PlcDataType.Bool);
    ThrowsAsync<InvalidOperationException>(() => controller.WriteAsync(settings, aiw, "1")).GetAwaiter().GetResult();
    ThrowsAsync<InvalidOperationException>(() => controller.WriteAsync(settings, input, "TRUE")).GetAwaiter().GetResult();
    ThrowsAsync<InvalidOperationException>(() => controller.WriteAsync(settings, q, "TRUE")).GetAwaiter().GetResult();
}

static void ConfigurationRoundTrip()
{
    var directory = Path.Combine(Path.GetTempPath(), "plc-register-tests", Guid.NewGuid().ToString("N"));
    var path = Path.Combine(directory, "config.json");
    try
    {
        var store = new JsonConfigurationStore(path);
        var register = RegisterDefinition.Create("Total", "VD8", PlcDataType.UDInt);
        var config = new AppConfiguration(1, new("10.0.0.2", 102, 0, 1, 750), new[] { register }, Array.Empty<RegisterDefinition>());
        store.SaveAsync(config).GetAwaiter().GetResult();
        var loaded = store.LoadAsync().GetAwaiter().GetResult();
        Assert(loaded.Connection.IpAddress == "10.0.0.2" && loaded.Connection.PollIntervalMilliseconds == 750, "Connection settings were not restored.");
        Assert(loaded.Registers.Single().Address == "VD8" && loaded.Registers.Single().DataType == PlcDataType.UDInt, "Register definition was not restored.");
    }
    finally
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}

static void BitWriteAndReadback()
{
    var fake = new MemoryTransport();
    fake.SetByte(PlcTransportArea.Memory, 0, 0b1000_0000);
    using var session = Session(fake);
    var bit = RegisterDefinition.Create("flag", "M0.0", PlcDataType.Bool);
    session.AddRegistersAsync(false, [bit]).GetAwaiter().GetResult();
    var row = session.Registers.Single();
    session.ReadOneAsync(row, false).GetAwaiter().GetResult();
    row.EditValue = "TRUE";
    var readback = session.WriteAsync(row, row.EditValue).GetAwaiter().GetResult();
    Assert(fake.ReadByte(PlcTransportArea.Memory, 0) == 0b1000_0001, "Bit write must leave M0.7 intact.");
    Assert(readback.DisplayValue == "TRUE" && !row.HasPendingEdit, "Successful bit readback should confirm only the target bit.");
    Assert(fake.Writes == 1, "Exactly one bit write was expected.");
}

static void UnconfirmedWriteRetainsEdit()
{
    var fake = new MemoryTransport { IgnoreWrites = true };
    using var session = Session(fake);
    session.AddRegistersAsync(false, [RegisterDefinition.Create("value", "VW0", PlcDataType.UInt)]).GetAwaiter().GetResult();
    var row = session.Registers.Single();
    session.ReadOneAsync(row, false).GetAwaiter().GetResult();
    row.EditValue = "100";
    session.WriteAsync(row, row.EditValue).GetAwaiter().GetResult();
    Assert(row.PlcValue == "0" && row.EditValue == "100", "Failed readback must not overwrite the PLC value or draft.");
    Assert(row.Validation.Contains("不一致"), "Mismatch should be surfaced to the user.");
}

static void StaleRowWriteBlocked()
{
    using var session = Session(new MemoryTransport());
    session.AddRegistersAsync(false,
        [RegisterDefinition.Create("A", "M0.0", PlcDataType.Bool), RegisterDefinition.Create("B", "M0.1", PlcDataType.Bool)]).GetAwaiter().GetResult();
    var first = session.Registers[0];
    var second = session.Registers[1];
    session.ReadOneAsync(first, false).GetAwaiter().GetResult();
    ThrowsAsync<InvalidOperationException>(() => session.WriteAsync(second, "TRUE")).GetAwaiter().GetResult();
}

static void UnsupportedAnalogIsolated()
{
    var fake = new MemoryTransport();
    fake.SetByte(PlcTransportArea.Memory, 0, 0b0000_0001);
    using var session = Session(fake);
    session.AddRegistersAsync(false,
        [RegisterDefinition.Create("analog", "AIW0", PlcDataType.Int), RegisterDefinition.Create("flag", "M0.0", PlcDataType.Bool)]).GetAwaiter().GetResult();
    var values = session.ReadAsync(false).GetAwaiter().GetResult();
    Assert(values.Count == 1 && values[0].DisplayValue == "TRUE", "M bit should still be read.");
    Assert(session.Registers[0].Validation.Contains("AIW"), "AIW row must explicitly say unsupported.");
    Assert(!fake.ReadAreas.Any(x => x.TransportArea == PlcTransportArea.Input), "Analog address must never read digital I as a substitute.");
}

static void TypeSwitchPreservesBits()
{
    var row = new RegisterRowViewModel(RegisterDefinition.Create("signed", "VD0", PlcDataType.DInt));
    row.Apply(new RegisterValue(row.Id, [255, 255, 255, 255], "-1", "DINT -1 / UDINT 4294967295", DateTimeOffset.UtcNow));
    row.EditValue = "-1";
    row.SetSignedMode(false);
    Assert(row.DataType == PlcDataType.UDInt && row.EditValue == "4294967295" && row.PlcValue == "4294967295",
        "Signed/unsigned toggle should reinterpret raw bits for both display and draft.");
    row.SetSignedMode(true);
    Assert(row.EditValue == "-1" && row.PlcValue == "-1", "Switching back should recover the original interpretation.");

    var noDraft = new RegisterRowViewModel(RegisterDefinition.Create("plc", "VD0", PlcDataType.DInt));
    noDraft.Apply(new RegisterValue(noDraft.Id, [255, 255, 255, 255], "-1", null, DateTimeOffset.UtcNow));
    noDraft.SetSignedMode(false);
    Assert(noDraft.PlcValue == "4294967295" && noDraft.EditValue == "4294967295",
        "Without a draft, converted PLC value must populate the edit box without writing.");
}

static void InvalidTypeConversion()
{
    var row = new RegisterRowViewModel(RegisterDefinition.Create("real", "VD0", PlcDataType.Real));
    row.EditValue = "1.5";
    row.DataType = PlcDataType.DInt;
    Assert(row.DataType == PlcDataType.Real && row.EditValue == "1.5" && !string.IsNullOrWhiteSpace(row.Validation),
        "Invalid fractional-to-integer conversion must preserve draft and selected type.");
}

static void InvalidImportBlocked()
{
    using var session = Session(new MemoryTransport());
    var invalid = RegisterDefinition.Create("input", "I0.0", PlcDataType.Bool) with { WriteEnabled = true };
    var config = new AppConfiguration(1, new(), [], [invalid]);
    var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
    using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(config, options));
    ThrowsAsync<InvalidDataException>(() => session.ImportAsync(stream)).GetAwaiter().GetResult();
    Assert(session.IoPoints.Count == 0, "Invalid imported rights must not change the active list.");

    var writableQ = RegisterDefinition.Create("output", "Q0.0", PlcDataType.Bool, true);
    using var qStream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new AppConfiguration(1, new(), [], [writableQ]), options));
    session.ImportAsync(qStream).GetAwaiter().GetResult();
    Assert(!session.IoPoints.Single().WriteEnabled, "Imported Q permission must reset to read-only.");
}

static void QueuedWriteCancelled()
{
    var fake = new BlockingReadTransport();
    using var controller = new PlcController(fake);
    var settings = new PlcConnectionSettings();
    var register = RegisterDefinition.Create("flag", "M0.0", PlcDataType.Bool);
    var reading = controller.ReadManyAsync(settings, [register]);
    fake.ReadStarted.Task.GetAwaiter().GetResult();
    var allowed = true;
    var writing = controller.WriteAsync(settings, register, "TRUE", shouldWrite: () => allowed);
    allowed = false;
    fake.ReleaseRead.TrySetResult();
    reading.GetAwaiter().GetResult();
    ThrowsAsync<InvalidOperationException>(async () => await writing).GetAwaiter().GetResult();
    Assert(fake.Writes == 0, "Queued write must not reach the PLC after freshness changes.");
}

static void BatchSelectionAndEmptyDrafts()
{
    var fake = new MemoryTransport();
    using var session = Session(fake);
    session.AddRegistersAsync(false,
        [RegisterDefinition.Create("first", "VW0", PlcDataType.UInt),
         RegisterDefinition.Create("unselected", "VW2", PlcDataType.UInt),
         RegisterDefinition.Create("second", "VD4", PlcDataType.DInt),
         RegisterDefinition.Create("empty", "MB8", PlcDataType.Byte)]).GetAwaiter().GetResult();
    session.ReadAsync(false).GetAwaiter().GetResult();
    var rows = session.Registers.ToArray();
    rows[0].Selected = true; rows[0].EditValue = "100";
    rows[1].EditValue = "200";
    rows[2].Selected = true; rows[2].EditValue = "-10";
    rows[3].Selected = true;
    var plan = session.PrepareBatchWrite(false);
    Assert(plan.Entries.Count == 2 && plan.SelectedCount == 3 && plan.EmptyCount == 1,
        "Only selected nonempty drafts should appear in the preview.");
    var result = session.ExecuteBatchWriteAsync(plan).GetAwaiter().GetResult();
    Assert(result.Succeeded == 2 && result.Failed == 0 && fake.Writes == 2, "Exactly two writes should be confirmed.");
    Assert(fake.ReadByte(PlcTransportArea.DataBlock, 0) == 0 && fake.ReadByte(PlcTransportArea.DataBlock, 1) == 100,
        "Selected word was not written.");
    Assert(fake.ReadByte(PlcTransportArea.DataBlock, 2) == 0 && rows[1].EditValue == "200",
        "Unselected draft must remain untouched.");
    Assert(!rows[0].HasPendingEdit && !rows[2].HasPendingEdit && fake.ReadByte(PlcTransportArea.Memory, 8) == 0,
        "Confirmed drafts should clear and selected empty rows should be skipped.");
}

static void BatchNoEligibleDraft()
{
    var fake = new MemoryTransport();
    using var session = Session(fake);
    session.AddRegistersAsync(false, [RegisterDefinition.Create("word", "VW0", PlcDataType.UInt)]).GetAwaiter().GetResult();
    session.ReadAsync(false).GetAwaiter().GetResult();
    var row = session.Registers.Single();
    row.EditValue = "10";
    Throws<InvalidOperationException>(() => session.PrepareBatchWrite(false));
    row.Selected = true;
    row.EditValue = " ";
    Throws<InvalidOperationException>(() => session.PrepareBatchWrite(false));
    Assert(fake.Writes == 0, "No eligible drafts must not reach the transport.");
}

static void BatchRejectsInvalidEntries()
{
    var fake = new MemoryTransport();
    using var session = Session(fake);
    session.AddRegistersAsync(false,
        [RegisterDefinition.Create("good", "VW0", PlcDataType.UInt),
         RegisterDefinition.Create("bit", "M0.0", PlcDataType.Bool),
         RegisterDefinition.Create("analog", "AIW0", PlcDataType.Int)]).GetAwaiter().GetResult();
    session.ReadAsync(false).GetAwaiter().GetResult();
    var rows = session.Registers.ToArray();
    rows[0].Selected = true; rows[0].EditValue = "9";
    rows[1].Selected = true; rows[1].EditValue = "TRUE";
    Throws<InvalidOperationException>(() => session.PrepareBatchWrite(false));
    rows[1].Selected = false;
    rows[2].Selected = true; rows[2].EditValue = "3";
    Throws<InvalidOperationException>(() => session.PrepareBatchWrite(false));
    rows[2].Selected = false;
    rows[0].EditValue = "65536";
    Throws<InvalidOperationException>(() => session.PrepareBatchWrite(false));
    Throws<InvalidOperationException>(() => session.PrepareBatchWrite(true));
    Assert(fake.Writes == 0, "Invalid selected entries must reject the whole batch before any send.");
}

static void BatchRejectsOverlapsAndRange()
{
    var fake = new MemoryTransport();
    using var session = Session(fake);
    session.AddRegistersAsync(false,
        [RegisterDefinition.Create("word", "VW0", PlcDataType.UInt),
         RegisterDefinition.Create("byte", "VB1", PlcDataType.Byte)]).GetAwaiter().GetResult();
    session.ReadAsync(false).GetAwaiter().GetResult();
    foreach (var row in session.Registers) { row.Selected = true; row.EditValue = "1"; }
    Throws<InvalidOperationException>(() => session.PrepareBatchWrite(false));
    Assert(fake.Writes == 0, "Overlapping physical bytes must block the batch.");

    var bad = session.Registers[1].Definition with { Address = "VB102400" };
    session.Registers[1].SetDefinition(bad);
    session.Registers[1].EditValue = "1";
    session.Registers[1].Apply(new RegisterValue(bad.Id, [0], "0", null, DateTimeOffset.UtcNow));
    Throws<ArgumentOutOfRangeException>(() => session.PrepareBatchWrite(false));
    Assert(fake.Writes == 0, "Out-of-range edits must not reach the transport.");
}

static void BatchStopsOnMismatch()
{
    var fake = new MemoryTransport { IgnoreWrites = true };
    using var session = Session(fake);
    session.AddRegistersAsync(false,
        [RegisterDefinition.Create("first", "VW0", PlcDataType.UInt),
         RegisterDefinition.Create("second", "VW2", PlcDataType.UInt)]).GetAwaiter().GetResult();
    session.ReadAsync(false).GetAwaiter().GetResult();
    foreach (var row in session.Registers) { row.Selected = true; row.EditValue = "5"; }
    var result = session.ExecuteBatchWriteAsync(session.PrepareBatchWrite(false)).GetAwaiter().GetResult();
    Assert(result.Succeeded == 0 && result.Failed == 1 && result.NotExecuted == 1 && fake.Writes == 1,
        "A mismatched readback must stop before the next write.");
    Assert(session.Registers[0].EditValue == "5" && session.Registers[1].EditValue == "5",
        "Failed and unexecuted drafts must remain available.");
}

static void BatchStopsOnTransportFailure()
{
    var fake = new MemoryTransport { FailWriteAt = 2 };
    using var session = Session(fake);
    session.AddRegistersAsync(false,
        [RegisterDefinition.Create("first", "VW0", PlcDataType.UInt),
         RegisterDefinition.Create("second", "VW2", PlcDataType.UInt),
         RegisterDefinition.Create("third", "VW4", PlcDataType.UInt)]).GetAwaiter().GetResult();
    session.ReadAsync(false).GetAwaiter().GetResult();
    foreach (var row in session.Registers) { row.Selected = true; row.EditValue = "7"; }
    var result = session.ExecuteBatchWriteAsync(session.PrepareBatchWrite(false)).GetAwaiter().GetResult();
    Assert(result.Succeeded == 1 && result.Failed == 1 && result.NotExecuted == 1 && fake.Writes == 2,
        "Batch must stop on the failing write without sending the third.");
    Assert(!session.Registers[0].HasPendingEdit && session.Registers[1].HasPendingEdit && session.Registers[2].HasPendingEdit,
        "Only confirmed drafts may be cleared.");
}

static void BatchStopsOnLaterEdit()
{
    var fake = new MemoryTransport();
    using var session = Session(fake);
    session.AddRegistersAsync(false,
        [RegisterDefinition.Create("first", "VW0", PlcDataType.UInt),
         RegisterDefinition.Create("second", "VW2", PlcDataType.UInt),
         RegisterDefinition.Create("third", "VW4", PlcDataType.UInt)]).GetAwaiter().GetResult();
    session.ReadAsync(false).GetAwaiter().GetResult();
    foreach (var row in session.Registers) { row.Selected = true; row.EditValue = "7"; }
    fake.AfterWrite = count => { if (count == 1) session.Registers[1].EditValue = "8"; };
    var result = session.ExecuteBatchWriteAsync(session.PrepareBatchWrite(false)).GetAwaiter().GetResult();
    Assert(result.Succeeded == 1 && result.Failed == 1 && result.NotExecuted == 1 && fake.Writes == 1,
        "A changed later draft must halt the batch after the already confirmed entry.");
}

static void BatchWriteLimit()
{
    var fake = new MemoryTransport();
    using var session = Session(fake);
    session.AddRegistersAsync(false, Enumerable.Range(0, 33)
        .Select(i => RegisterDefinition.Create($"byte{i}", $"MB{i}", PlcDataType.Byte))).GetAwaiter().GetResult();
    session.ReadAsync(false).GetAwaiter().GetResult();
    foreach (var row in session.Registers) { row.Selected = true; row.EditValue = "1"; }
    Throws<InvalidOperationException>(() => session.PrepareBatchWrite(false));
    Assert(fake.Writes == 0, "Oversized batches must fail before transmission.");
}

static void BatchCancelledWhileQueued()
{
    var fake = new MemoryTransport();
    using var controller = new PlcController(fake);
    var path = Path.Combine(Path.GetTempPath(), "plc-register-tests", Guid.NewGuid().ToString("N"), "config.json");
    using var session = new AppSession(new JsonConfigurationStore(path), controller);
    session.InitializeAsync().GetAwaiter().GetResult();
    session.AddRegistersAsync(false, [RegisterDefinition.Create("word", "VW0", PlcDataType.UInt)]).GetAwaiter().GetResult();
    session.ReadAsync(false).GetAwaiter().GetResult();
    var row = session.Registers.Single();
    row.Selected = true; row.EditValue = "11";
    var plan = session.PrepareBatchWrite(false);
    fake.BlockNextRead = true;
    var reading = controller.ReadManyAsync(session.Connection, [row.Definition]);
    fake.ReadStarted.Task.GetAwaiter().GetResult();
    var writing = session.ExecuteBatchWriteAsync(plan);
    row.EditValue = "12";
    fake.ReleaseRead.TrySetResult();
    reading.GetAwaiter().GetResult();
    var result = writing.GetAwaiter().GetResult();
    Assert(result.Succeeded == 0 && result.Failed == 1 && fake.Writes == 0,
        "A queued write must recheck the draft immediately before transmission.");
}

static void SelectedReadSubset()
{
    var fake = new MemoryTransport();
    fake.SetByte(PlcTransportArea.DataBlock, 0, 17);
    fake.SetByte(PlcTransportArea.Memory, 0, 25);
    using var session = Session(fake);
    session.AddRegistersAsync(false,
        [RegisterDefinition.Create("selected", "VB0", PlcDataType.Byte),
         RegisterDefinition.Create("unselected", "MB0", PlcDataType.Byte)]).GetAwaiter().GetResult();
    var rows = session.Registers.ToArray();
    var values = session.ReadSelectedAsync(false, [rows[0].Id]).GetAwaiter().GetResult();
    Assert(values.Count == 1 && values[0].DisplayValue == "17" && rows[0].PlcValue == "17",
        "Selected row should receive its PLC value.");
    Assert(rows[1].LastRead is null && fake.ReadAreas.Count == 1 &&
           fake.ReadAreas.Single().TransportArea == PlcTransportArea.DataBlock,
        "Unselected memory area must not be requested or updated.");
    Throws<InvalidOperationException>(() => session.ReadSelectedAsync(false, []).GetAwaiter().GetResult());
}

static void SelectedReadRejectsAnalog()
{
    var fake = new MemoryTransport();
    using var session = Session(fake);
    session.AddRegistersAsync(false,
        [RegisterDefinition.Create("analog", "AIW0", PlcDataType.Int),
         RegisterDefinition.Create("word", "VW0", PlcDataType.UInt)]).GetAwaiter().GetResult();
    Throws<NotSupportedException>(() => session.ReadSelectedAsync(false,
        session.Registers.Select(row => row.Id).ToArray()).GetAwaiter().GetResult());
    Assert(fake.ReadAreas.Count == 0, "Unsupported selected AIW must not silently produce a partial cycle.");
}

static void CoalescedReads()
{
    var fake = new MemoryTransport();
    fake.SetByte(PlcTransportArea.DataBlock, 0, 0x12);
    fake.SetByte(PlcTransportArea.DataBlock, 1, 0x34);
    fake.SetByte(PlcTransportArea.DataBlock, 2, 0x56);
    using var controller = new PlcController(fake);
    var definitions = new[]
    {
        RegisterDefinition.Create("bit", "V0.1", PlcDataType.Bool),
        RegisterDefinition.Create("word", "VW0", PlcDataType.UInt),
        RegisterDefinition.Create("byte", "VB2", PlcDataType.Byte),
        RegisterDefinition.Create("distant", "VB100", PlcDataType.Byte),
        RegisterDefinition.Create("memory", "M0.0", PlcDataType.Bool)
    };
    var values = controller.ReadManyAsync(new(), definitions).GetAwaiter().GetResult();
    Assert(values[0].DisplayValue == "TRUE" && values[1].DisplayValue == "4660" && values[2].DisplayValue == "86",
        "Values must be sliced from the shared big-endian byte window.");
    Assert(fake.ReadAreas.Count == 3, "Expected merged VB0–VB2, distant VB100 and separate M0 requests.");
    Assert(fake.ReadAreas.Any(x => x.TransportArea == PlcTransportArea.DataBlock && x.ByteOffset == 0 && x.Width == 3),
        "Overlapping V bit/word and adjacent byte must be read as one window.");
}

static void AddressChangedDuringRead()
{
    var fake = new BlockingReadTransport();
    using var session = Session(fake);
    session.AddRegistersAsync(false, [RegisterDefinition.Create("flag", "M0.0", PlcDataType.Bool)]).GetAwaiter().GetResult();
    var row = session.Registers.Single();
    var reading = session.ReadOneAsync(row, false);
    fake.ReadStarted.Task.GetAwaiter().GetResult();
    session.UpdateRegisterAsync(row, row.Definition with { Address = "M0.1" }, false).GetAwaiter().GetResult();
    fake.ReleaseRead.TrySetResult();
    ThrowsAsync<InvalidOperationException>(async () => await reading).GetAwaiter().GetResult();
    Assert(row.Address == "M0.1" && row.PlcValue == "—" && row.LastRead is null,
        "Old M0.0 read must not populate the edited M0.1 row.");
}

static void WifiSubnetScope()
{
    var scope = new WifiSubnet("192.168.1.122", 24).CreateScanScope();
    Assert(scope.Cidr == "192.168.1.0/24" && !scope.LimitedTo24 && scope.Candidates.Count == 253,
        "The /24 scope must contain at most 253 other hosts.");
    Assert(scope.Candidates.Contains("192.168.1.3") && !scope.Candidates.Contains("192.168.1.122"),
        "PLC candidate must be present and phone address excluded.");
    var wide = new WifiSubnet("192.168.2.122", 23).CreateScanScope();
    Assert(wide.LimitedTo24 && wide.Cidr == "192.168.2.0/24" && !wide.Candidates.Contains("192.168.3.3"),
        "Large subnets must be bounded to the phone's /24.");
    Assert(new WifiSubnet("10.0.0.5", 30).CreateScanScope().Candidates.SequenceEqual(new[] { "10.0.0.6" }),
        "Narrow subnet should only scan actual peer hosts.");
    Throws<ArgumentException>(() => new WifiSubnet("10.0.0.1", 32).CreateScanScope());
}

static void DiscoveryResults()
{
    var probe = new FakeDiscoveryProbe();
    probe.Results["192.168.1.3"] = new(true, true);
    probe.Results["192.168.1.7"] = new(true, false);
    var discovery = new PlcDiscoveryService(probe);
    var results = discovery.ScanAsync(new WifiSubnet("192.168.1.122", 24), new(), null, CancellationToken.None)
        .GetAwaiter().GetResult();
    Assert(results.Count == 2 && results[0].IpAddress == "192.168.1.3" && results[0].Verified,
        "Only successful S7 handshakes can be marked verified.");
    Assert(results[1].IpAddress == "192.168.1.7" && !results[1].Verified,
        "Open TCP without S7 handshake must stay unverified.");
    Assert(probe.Calls == 253, "Only bounded candidates should be probed.");
}

static void CancelledDiscovery()
{
    var probe = new FakeDiscoveryProbe();
    var discovery = new PlcDiscoveryService(probe);
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    ThrowsAsync<OperationCanceledException>(() => discovery.ScanAsync(
        new WifiSubnet("192.168.1.122", 24), new(), null, cancellation.Token)).GetAwaiter().GetResult();
    Assert(probe.Calls == 0, "Cancelled scan must not touch network hosts.");
}

static void BoundedDiscoveryConcurrency()
{
    var probe = new DelayedDiscoveryProbe();
    var discovery = new PlcDiscoveryService(probe);
    discovery.ScanAsync(new WifiSubnet("10.0.0.1", 27), new(), null, CancellationToken.None)
        .GetAwaiter().GetResult();
    Assert(probe.MaximumActive <= 4 && probe.MaximumActive > 1,
        "Scanning should be parallel but never open more than four probes at a time.");
}

static void DiscoveryCancellationWhileRunning()
{
    var probe = new DelayedDiscoveryProbe { BlockUntilCancelled = true };
    var discovery = new PlcDiscoveryService(probe);
    using var cancellation = new CancellationTokenSource();
    var scanning = discovery.ScanAsync(new WifiSubnet("192.168.1.1", 24), new(), null, cancellation.Token);
    probe.Started.Task.GetAwaiter().GetResult();
    cancellation.Cancel();
    ThrowsAsync<OperationCanceledException>(async () => await scanning).GetAwaiter().GetResult();
    Assert(probe.Calls <= 4, "Cancellation must not start queued hosts after the first bounded wave.");
}

static AppSession Session(IPlcTransport transport)
{
    var path = Path.Combine(Path.GetTempPath(), "plc-register-tests", Guid.NewGuid().ToString("N"), "config.json");
    var session = new AppSession(new JsonConfigurationStore(path), new PlcController(transport));
    session.InitializeAsync().GetAwaiter().GetResult();
    return session;
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

sealed class NoConnectTransport : IPlcTransport
{
    public Task ConnectAsync(PlcConnectionSettings settings, CancellationToken cancellationToken) => throw new InvalidOperationException("Should not connect.");
    public Task<byte[]> ReadAsync(PlcAccess access, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected read.");
    public Task WriteAsync(PlcAccess access, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected write.");
    public void Disconnect() { }
    public void Dispose() { }
}

sealed class MemoryTransport : IPlcTransport
{
    private readonly Dictionary<PlcTransportArea, byte[]> _areas = new();
    public bool IgnoreWrites { get; set; }
    public int? FailWriteAt { get; set; }
    public Action<int>? AfterWrite { get; set; }
    public bool BlockNextRead { get; set; }
    public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ReleaseRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Writes { get; private set; }
    public List<PlcAccess> ReadAreas { get; } = [];

    public MemoryTransport()
    {
        foreach (var area in Enum.GetValues<PlcTransportArea>()) _areas[area] = new byte[1024];
    }

    public void SetByte(PlcTransportArea area, int offset, byte value) => _areas[area][offset] = value;
    public byte ReadByte(PlcTransportArea area, int offset) => _areas[area][offset];
    public Task ConnectAsync(PlcConnectionSettings settings, CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task<byte[]> ReadAsync(PlcAccess access, CancellationToken cancellationToken)
    {
        if (BlockNextRead)
        {
            BlockNextRead = false;
            ReadStarted.TrySetResult();
            await ReleaseRead.Task.WaitAsync(cancellationToken);
        }
        ReadAreas.Add(access);
        return _areas[access.TransportArea].AsSpan(access.ByteOffset, access.Width).ToArray();
    }

    public Task WriteAsync(PlcAccess access, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        if (access.ReadOnly || access.TransportArea == PlcTransportArea.Input) throw new InvalidOperationException("Read-only area.");
        Writes++;
        if (Writes == FailWriteAt) throw new InvalidOperationException("Simulated transport failure.");
        if (!IgnoreWrites)
        {
            if (access.BitOffset is { } bit)
            {
                var mask = 1 << bit;
                _areas[access.TransportArea][access.ByteOffset] = (byte)(
                    data.Span[0] == 0
                        ? _areas[access.TransportArea][access.ByteOffset] & ~mask
                        : _areas[access.TransportArea][access.ByteOffset] | mask);
            }
            else data.Span.CopyTo(_areas[access.TransportArea].AsSpan(access.ByteOffset, access.Width));
        }
        AfterWrite?.Invoke(Writes);
        return Task.CompletedTask;
    }

    public void Disconnect() { }
    public void Dispose() { }
}

sealed class BlockingReadTransport : IPlcTransport
{
    public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ReleaseRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Writes { get; private set; }
    public Task ConnectAsync(PlcConnectionSettings settings, CancellationToken cancellationToken) => Task.CompletedTask;
    public async Task<byte[]> ReadAsync(PlcAccess access, CancellationToken cancellationToken)
    {
        ReadStarted.TrySetResult();
        await ReleaseRead.Task.WaitAsync(cancellationToken);
        return [0];
    }
    public Task WriteAsync(PlcAccess access, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        Writes++;
        return Task.CompletedTask;
    }
    public void Disconnect() { }
    public void Dispose() { }
}

sealed class FakeDiscoveryProbe : IPlcDiscoveryProbe
{
    private int _calls;
    public int Calls => Volatile.Read(ref _calls);
    public Dictionary<string, DiscoveryProbeResult> Results { get; } = [];

    public Task<DiscoveryProbeResult> ProbeAsync(string ipAddress, WifiSubnet subnet,
        PlcConnectionSettings settings, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult(Results.GetValueOrDefault(ipAddress, new(false, false)));
    }
}

sealed class DelayedDiscoveryProbe : IPlcDiscoveryProbe
{
    private int _active;
    private int _maximumActive;
    private int _calls;
    public int Calls => Volatile.Read(ref _calls);
    public int MaximumActive => Volatile.Read(ref _maximumActive);
    public bool BlockUntilCancelled { get; set; }
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<DiscoveryProbeResult> ProbeAsync(string ipAddress, WifiSubnet subnet,
        PlcConnectionSettings settings, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        var active = Interlocked.Increment(ref _active);
        while (true)
        {
            var maximum = Volatile.Read(ref _maximumActive);
            if (active <= maximum || Interlocked.CompareExchange(ref _maximumActive, active, maximum) == maximum) break;
        }
        Started.TrySetResult();
        try
        {
            await Task.Delay(BlockUntilCancelled ? TimeSpan.FromMinutes(1) : TimeSpan.FromMilliseconds(15), cancellationToken);
            return new(false, false);
        }
        finally { Interlocked.Decrement(ref _active); }
    }
}
