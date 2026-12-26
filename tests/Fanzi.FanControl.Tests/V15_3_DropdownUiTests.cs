using System;
using System.Collections.Generic;
using System.Linq;
using Fanzi.FanControl.Services;
using Fanzi.FanControl.Services.Tools;
using Fanzi.FanControl.ViewModels;
using Xunit;

namespace Fanzi.FanControl.Tests;

/// <summary>v15.3.0: DogGuard-style dropdown UI - network dropdown filters/ports (Cache X-Ray), geo location labels, dropdown option lists.</summary>
public sealed class V15_3_DropdownUiTests
{
    [Fact]
    public void GeoLocationResolver_classifies_local_and_private_addresses_without_network()
    {
        Assert.Equal("This PC (loopback)", GeoLocationResolver.DescribeLocal("127.0.0.1"));
        Assert.Equal("This PC (loopback)", GeoLocationResolver.DescribeLocal("localhost"));
        Assert.Equal("This PC (loopback)", GeoLocationResolver.DescribeLocal("::1"));
        Assert.StartsWith("Private LAN", GeoLocationResolver.DescribeLocal("192.168.1.20"));
        Assert.StartsWith("Private LAN", GeoLocationResolver.DescribeLocal("10.0.0.5"));
        Assert.StartsWith("Private LAN", GeoLocationResolver.DescribeLocal("172.16.4.4"));
        Assert.StartsWith("Link-local", GeoLocationResolver.DescribeLocal("169.254.10.1"));
        Assert.Equal("", GeoLocationResolver.DescribeLocal("8.8.8.8")); // public -> needs lookup
    }

    [Fact]
    public void PortViewVm_describes_listener_and_outbound_rows_and_blocking()
    {
        var listener = PortViewVm.FromListener(new PortScanResult(445, PortState.Open, "System", 4));
        Assert.Equal("LISTENING", listener.KindBadge);
        Assert.True(listener.CanClose);
        Assert.Equal("Close port", listener.ActionLabel);
        Assert.Contains("445", listener.Remote);

        var conn = PortViewVm.FromConnection(new ActiveTcpConnection(900, "chrome", "10.0.0.2:50000", "142.250.1.1:443", 443, "ESTABLISHED", false, false));
        Assert.Equal("OUTBOUND", conn.KindBadge);
        Assert.Equal("443", conn.Port.ToString());
        Assert.Equal("142.250.1.1", conn.RemoteHostName);
        Assert.Contains("https", conn.RemoteText, StringComparison.OrdinalIgnoreCase);

        conn.MarkBlocked(true);
        Assert.Equal("BLOCKED", conn.KindBadge);
        Assert.False(conn.CanClose);
        Assert.Equal("Blocked ✓", conn.ActionLabel);
    }

    [Fact]
    public void CacheViewModel_network_dropdown_defaults_and_filter_options_exist()
    {
        var vm = new CacheViewModel();
        Assert.Equal(new[] { "All connection changes", "Opened", "Closed", "Ports closed from here" }, vm.NetworkFilterOptions);
        Assert.Equal(new[] { "Live connections & places", "Listening ports & blocked ports" }, vm.NetworkModeOptions);
        Assert.True(vm.IsNetworkPanelExpanded);
        Assert.False(vm.IsNetworkPortsMode);

        vm.ToggleNetworkPanelCommand.Execute(null);
        Assert.False(vm.IsNetworkPanelExpanded);
        vm.ToggleNetworkPanelCommand.Execute(null);
        Assert.True(vm.IsNetworkPanelExpanded);
    }

    [Fact]
    public void CacheViewModel_ports_mode_switches_the_list_and_filter_choices_apply()
    {
        var vm = new CacheViewModel();
        vm.SelectedNetworkModeIndex = 1;
        Assert.True(vm.IsNetworkPortsMode);
        vm.SelectedNetworkFilterIndex = 2; // blocked
        Assert.Equal(0, vm.VisiblePorts.Count);
        Assert.Contains("closed from here", vm.NetworkSummaryText);
    }

    [Fact]
    public void Chevron_converter_returns_down_when_expanded_and_right_when_closed()
    {
        var conv = Fanzi.FanControl.Converters.ChevronConverter.Instance;
        Assert.Equal("▾", conv.Convert(true, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("▸", conv.Convert(false, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture));
    }
}
