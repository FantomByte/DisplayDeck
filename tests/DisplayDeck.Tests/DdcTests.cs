using DisplayDeck.Display;

namespace DisplayDeck.Tests;

/// <summary>Reading which inputs a monitor has from its DDC/CI capabilities string.</summary>
public class DdcTests
{
    [Theory]
    // The usual form: inputs listed after VCP code 60.
    [InlineData("(prot(monitor)type(lcd)model(U2720Q)cmds(01 02 03 07 0C E3 F3)vcp(02 04 05 08 10 12 14(01 04 05 06 08 09 0B 0C) 16 18 1A 52 60(0F 10 11 12 1B) AA(01 02 04) D6(01 04 05) DC(00 03 05) DF E0 E1 E2(00 1D 01 02 04 0E 12 14 23 24 27) F0(0C) F1 F2 FD)mccs_ver(2.1))",
                new[] { 0x0F, 0x10, 0x11, 0x12, 0x1B })]
    // Another order, extra spaces.
    [InlineData("(prot(monitor)type(LCD)model(27GP850)vcp(10 12 60( 11 12 0F ) 62 8D(01 02))mccs_ver(2.1))", new[] { 0x11, 0x12, 0x0F })]
    // Without spaces between the codes.
    [InlineData("(vcp(10 12 60(0F1112) D6(0104)))", new[] { 0x0F, 0x11, 0x12 })]
    // 60 first in the list.
    [InlineData("(vcp(60(03 11)10 12))", new[] { 0x03, 0x11 })]
    public void Finds_the_inputs(string caps, int[] expected) => Assert.Equal(expected, Ddc.ParseInputs(caps));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("(prot(monitor)vcp(10 12 62))")]               // no input list
    [InlineData("(vcp(10 12 D6(01 04) E60(01)) vcpname(60(Input)))")] // "60" inside other codes or names doesn't count
    public void No_input_list(string? caps) => Assert.Empty(Ddc.ParseInputs(caps));

    [Theory]
    [InlineData("HDMI 1", 0x11), InlineData("hdmi1", 0x11), InlineData("DisplayPort 2", 0x10), InlineData("USB-C", 0x1B)]
    [InlineData("0x0F", 0x0F), InlineData("17", 0x11)]
    public void Reads_an_input(string s, int code) => Assert.Equal(code, Ddc.ParseInput(s));

    [Theory]
    [InlineData(null), InlineData(""), InlineData("Toaster")]
    public void Not_an_input(string? s) => Assert.Null(Ddc.ParseInput(s));

    [Fact]
    public void Names_round_trip()
    {
        foreach (var code in new[] { 0x01, 0x03, 0x0F, 0x10, 0x11, 0x12, 0x1B })
            Assert.Equal(code, Ddc.ParseInput(Ddc.InputName(code)));
        Assert.Equal("Input 0x7F", Ddc.InputName(0x7F));
    }
}
