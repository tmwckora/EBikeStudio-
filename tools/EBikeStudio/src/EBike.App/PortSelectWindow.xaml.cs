using System.Windows;
using EBike.Core;
using EBike.Core.Transport;

namespace EBike.App;

public partial class PortSelectWindow : Window
{
    private sealed record ChannelItem(ushort Channel, string Name)
    {
        public override string ToString() => Name;
    }

    /// <summary>The chosen port configuration; set only when the dialog returns true.</summary>
    public LinkSelection? Result { get; private set; }

    public PortSelectWindow()
    {
        InitializeComponent();
        RefreshPorts();

        foreach (var (channel, name) in PcanTransport.UsbChannels())
            CanChannelCombo.Items.Add(new ChannelItem(channel, name));
        if (CanChannelCombo.Items.Count > 0) CanChannelCombo.SelectedIndex = 0;
    }

    private void RefreshPorts()
    {
        string? previous = ComPortCombo.SelectedItem as string;
        ComPortCombo.Items.Clear();
        foreach (string name in SerialTransport.GetPortNames().OrderBy(n => n))
            ComPortCombo.Items.Add(name);

        if (previous is not null && ComPortCombo.Items.Contains(previous))
            ComPortCombo.SelectedItem = previous;
        else if (ComPortCombo.Items.Count > 0)
            ComPortCombo.SelectedIndex = 0;
    }

    private void RefreshPortsBtn_Click(object sender, RoutedEventArgs e) => RefreshPorts();

    private void Port_Checked(object sender, RoutedEventArgs e)
    {
        // Guard against the Checked event firing before InitializeComponent completes
        // (SimRadio IsChecked=True raises Checked while later elements are still null).
        if (UartPanel is null || CanPanel is null || HintText is null) return;

        UartPanel.Visibility = UartRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CanPanel.Visibility = CanRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        HintText.Text = UartRadio.IsChecked == true ? "UART：請選擇 COM 埠"
            : CanRadio.IsChecked == true ? "CAN：請選擇 PCAN 通道"
            : "預設為模擬模式";
    }

    private void LaunchBtn_Click(object sender, RoutedEventArgs e)
    {
        if (UartRadio.IsChecked == true)
        {
            if (ComPortCombo.SelectedItem is not string port || port.Length == 0)
            {
                HintText.Text = "請先選擇一個 COM 埠（可按「重新整理」）";
                return;
            }
            Result = new LinkSelection { Mode = LinkMode.Uart, PortName = port };
        }
        else if (CanRadio.IsChecked == true)
        {
            ushort channel = (CanChannelCombo.SelectedItem as ChannelItem)?.Channel ?? (ushort)0x51;
            Result = new LinkSelection { Mode = LinkMode.Can, PcanChannel = channel };
        }
        else
        {
            Result = LinkSelection.Simulation;
        }

        DialogResult = true;
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}