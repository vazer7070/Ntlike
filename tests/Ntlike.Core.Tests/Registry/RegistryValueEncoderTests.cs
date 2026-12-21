using Ntlike.Core.Registry;

namespace Ntlike.Core.Tests.Registry;

public class RegistryValueEncoderTests
{
    [Theory]
    [InlineData(RegistryValueType.String, 1)]
    [InlineData(RegistryValueType.ExpandString, 2)]
    [InlineData(RegistryValueType.Binary, 3)]
    [InlineData(RegistryValueType.DWord, 4)]
    [InlineData(RegistryValueType.MultiString, 7)]
    [InlineData(RegistryValueType.QWord, 11)]
    [InlineData(RegistryValueType.None, 0)]
    public void Native_types_match_win32_constants(RegistryValueType type, int expected)
    {
        Assert.Equal(expected, RegistryValueEncoder.NativeType(type));
    }

    [Fact]
    public void Unknown_type_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RegistryValueEncoder.NativeType((RegistryValueType)42));
        Assert.Throws<ArgumentOutOfRangeException>(() => RegistryValueEncoder.Encode((RegistryValueType)42, "1"));
        Assert.Equal("42", RegistryValueEncoder.TypeLabel((RegistryValueType)42));
    }

    [Theory]
    [InlineData(RegistryValueType.String, "AB", "410042000000")]
    [InlineData(RegistryValueType.String, "", "0000")]
    [InlineData(RegistryValueType.String, null, "0000")]
    [InlineData(RegistryValueType.String, "é", "E9000000")]
    [InlineData(RegistryValueType.ExpandString, "%A%", "250041002500" + "0000")]
    [InlineData(RegistryValueType.MultiString, "a\r\nb", "61000000" + "62000000" + "0000")]
    [InlineData(RegistryValueType.MultiString, "a\n\nb", "61000000" + "0000" + "62000000" + "0000")]
    [InlineData(RegistryValueType.MultiString, "", "0000")]
    [InlineData(RegistryValueType.DWord, "42", "2A000000")]
    [InlineData(RegistryValueType.DWord, "0x2A", "2A000000")]
    [InlineData(RegistryValueType.DWord, " 0XdeadBEEF ", "EFBEADDE")]
    [InlineData(RegistryValueType.DWord, "-1", "FFFFFFFF")]
    [InlineData(RegistryValueType.DWord, "4294967295", "FFFFFFFF")]
    [InlineData(RegistryValueType.QWord, "0x0102030405060708", "0807060504030201")]
    [InlineData(RegistryValueType.QWord, "-1", "FFFFFFFFFFFFFFFF")]
    [InlineData(RegistryValueType.QWord, "1", "0100000000000000")]
    [InlineData(RegistryValueType.Binary, "01,ff", "01FF")]
    [InlineData(RegistryValueType.Binary, "01 FF", "01FF")]
    [InlineData(RegistryValueType.Binary, "01ff", "01FF")]
    [InlineData(RegistryValueType.Binary, "", "")]
    [InlineData(RegistryValueType.None, "00", "00")]
    public void Encodes_data_like_RegSetValueEx_expects(RegistryValueType type, string? data, string expected)
    {
        Assert.Equal(expected, Convert.ToHexString(RegistryValueEncoder.Encode(type, data)));
    }

    [Theory]
    [InlineData(RegistryValueType.DWord, "", typeof(FormatException))]
    [InlineData(RegistryValueType.DWord, null, typeof(FormatException))]
    [InlineData(RegistryValueType.DWord, "abc", typeof(FormatException))]
    [InlineData(RegistryValueType.DWord, "0x", typeof(FormatException))]
    [InlineData(RegistryValueType.DWord, "4294967296", typeof(FormatException))]
    [InlineData(RegistryValueType.DWord, "0x1FFFFFFFF", typeof(OverflowException))]
    [InlineData(RegistryValueType.QWord, "18446744073709551616", typeof(OverflowException))]
    [InlineData(RegistryValueType.QWord, " ", typeof(FormatException))]
    [InlineData(RegistryValueType.Binary, "0", typeof(FormatException))]
    [InlineData(RegistryValueType.Binary, "zz", typeof(FormatException))]
    public void Invalid_data_is_rejected(RegistryValueType type, string? data, Type exception)
    {
        Assert.Throws(exception, () => RegistryValueEncoder.Encode(type, data));
    }

    [Fact]
    public void Multi_string_items_are_split_like_the_reg_writer()
    {
        Assert.Empty(RegistryValueEncoder.SplitMultiString(null));
        Assert.Empty(RegistryValueEncoder.SplitMultiString(string.Empty));
        Assert.Equal(["a", "b"], RegistryValueEncoder.SplitMultiString("a\nb"));
        Assert.Equal(["a", "b", string.Empty], RegistryValueEncoder.SplitMultiString("a\r\nb\n"));
        Assert.Equal("0000", Convert.ToHexString(RegistryValueEncoder.EncodeMultiString([])));
        Assert.Equal("6100000000000000", Convert.ToHexString(RegistryValueEncoder.EncodeMultiString(["a", string.Empty])));
    }

    [Fact]
    public void Decodes_strings_read_from_the_registry()
    {
        Assert.Equal("A", RegistryValueEncoder.DecodeString([0x41, 0, 0, 0]));
        Assert.Equal("A", RegistryValueEncoder.DecodeString([0x41, 0, 0, 0, 0, 0]));
        Assert.Equal("A", RegistryValueEncoder.DecodeString([0x41, 0, 0x42]));
        Assert.Equal(string.Empty, RegistryValueEncoder.DecodeString([]));
        Assert.Equal("a\nb", RegistryValueEncoder.DecodeMultiString(RegistryValueEncoder.Encode(RegistryValueType.MultiString, "a\nb")));
        Assert.Equal("a\n\nb", RegistryValueEncoder.DecodeMultiString(RegistryValueEncoder.Encode(RegistryValueType.MultiString, "a\n\nb")));
        Assert.Equal(string.Empty, RegistryValueEncoder.DecodeMultiString([0, 0]));
        Assert.Equal(string.Empty, RegistryValueEncoder.DecodeMultiString([0, 0, 0, 0]));
    }

    [Fact]
    public void Valid_operations_pass_validation()
    {
        Assert.Null(RegistryValueEncoder.Validate(RegistryOperation.SetDword(@"HKLM\SOFTWARE\X", "A", 1)));
        Assert.Null(RegistryValueEncoder.Validate(RegistryOperation.SetString(@"HKLM\SOFTWARE\X", null, string.Empty)));
        Assert.Null(RegistryValueEncoder.Validate(new RegistryOperation { Key = @"HKLM\SOFTWARE\X", Type = RegistryValueType.String, Data = null }));
        Assert.Null(RegistryValueEncoder.Validate(RegistryOperation.DeleteValue(@"HKLM\SOFTWARE\X", "A")));
        Assert.Null(RegistryValueEncoder.Validate(RegistryOperation.DeleteKey(@"HKLM\SOFTWARE\X")));
        Assert.Null(RegistryValueEncoder.Validate(new RegistryOperation { Kind = RegistryOperationKind.CreateKey, Key = @"HKLM\SOFTWARE\X", Type = (RegistryValueType)42 }));
    }

    [Theory]
    [InlineData(RegistryOperationKind.SetValue, @"HKLM\SOFTWARE\X", RegistryValueType.DWord, "x", "donnée « x » invalide pour le type REG_DWORD")]
    [InlineData(RegistryOperationKind.SetValue, @"HKLM\SOFTWARE\X", RegistryValueType.DWord, null, "invalide pour le type REG_DWORD")]
    [InlineData(RegistryOperationKind.SetValue, @"HKLM\SOFTWARE\X", RegistryValueType.QWord, "1.5", "REG_QWORD")]
    [InlineData(RegistryOperationKind.SetValue, @"HKLM\SOFTWARE\X", RegistryValueType.Binary, "0g", "REG_BINARY")]
    [InlineData(RegistryOperationKind.SetValue, @"HKLM\SOFTWARE\X", (RegistryValueType)42, "1", "type de valeur inconnu (42)")]
    [InlineData((RegistryOperationKind)9, @"HKLM\SOFTWARE\X", RegistryValueType.DWord, "1", "nature d'opération inconnue (9)")]
    [InlineData(RegistryOperationKind.SetValue, " ", RegistryValueType.DWord, "1", "clé de registre vide")]
    [InlineData(RegistryOperationKind.DeleteKey, "", RegistryValueType.DWord, null, "clé de registre vide")]
    public void Invalid_operations_are_described(RegistryOperationKind kind, string key, RegistryValueType type, string? data, string message)
    {
        var error = RegistryValueEncoder.Validate(new RegistryOperation { Kind = kind, Key = key, Name = "A", Type = type, Data = data });

        Assert.NotNull(error);
        Assert.Contains(message, error);
    }

    [Theory]
    [InlineData(RegistryValueType.String, "REG_SZ")]
    [InlineData(RegistryValueType.ExpandString, "REG_EXPAND_SZ")]
    [InlineData(RegistryValueType.MultiString, "REG_MULTI_SZ")]
    [InlineData(RegistryValueType.DWord, "REG_DWORD")]
    [InlineData(RegistryValueType.QWord, "REG_QWORD")]
    [InlineData(RegistryValueType.Binary, "REG_BINARY")]
    [InlineData(RegistryValueType.None, "REG_NONE")]
    public void Type_labels_use_win32_names(RegistryValueType type, string label)
    {
        Assert.Equal(label, RegistryValueEncoder.TypeLabel(type));
    }
}
