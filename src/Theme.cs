// Dark theme for the whole app: colours plus styles/templates for every control type used.
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;

namespace GhostCoach
{
    public static class Theme
    {
        public const string Bg = "#0E1014", Sidebar = "#12151A", Card = "#191C23", CardBorder = "#262B35",
            Field = "#11141A", Text = "#E8ECF1", Dim = "#9AA3AF", Accent = "#4F8CFF", Good = "#2ECC71", Warn = "#F5B041", Bad = "#EB4D4B";

        const string Xaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <SolidColorBrush x:Key='BgBrush' Color='#0E1014'/>
  <SolidColorBrush x:Key='SidebarBrush' Color='#12151A'/>
  <SolidColorBrush x:Key='CardBrush' Color='#191C23'/>
  <SolidColorBrush x:Key='CardBorderBrush' Color='#262B35'/>
  <SolidColorBrush x:Key='FieldBrush' Color='#11141A'/>
  <SolidColorBrush x:Key='TextBrush' Color='#E8ECF1'/>
  <SolidColorBrush x:Key='DimBrush' Color='#9AA3AF'/>
  <SolidColorBrush x:Key='AccentBrush' Color='#4F8CFF'/>

  <Style TargetType='TextBlock'>
    <Setter Property='Foreground' Value='#E8ECF1'/>
  </Style>

  <Style TargetType='ToolTip'>
    <Setter Property='Background' Value='#222731'/>
    <Setter Property='Foreground' Value='#E8ECF1'/>
    <Setter Property='BorderBrush' Value='#343A46'/>
  </Style>

  <!-- Buttons -->
  <Style TargetType='Button'>
    <Setter Property='Foreground' Value='#E8ECF1'/>
    <Setter Property='Background' Value='#252A34'/>
    <Setter Property='BorderBrush' Value='#333A46'/>
    <Setter Property='Padding' Value='14,7'/>
    <Setter Property='Margin' Value='0,0,8,0'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='FontSize' Value='13'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='8' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.85'/><Setter TargetName='b' Property='BorderBrush' Value='#4A5263'/></Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.7'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter TargetName='b' Property='Opacity' Value='0.4'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='PrimaryButton' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Background' Value='#4F8CFF'/>
    <Setter Property='BorderBrush' Value='#4F8CFF'/>
    <Setter Property='Foreground' Value='White'/>
  </Style>

  <!-- Toggle-style checkbox -->
  <Style TargetType='CheckBox'>
    <Setter Property='Foreground' Value='#E8ECF1'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Margin' Value='0,4,18,4'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <Grid Background='Transparent'>
            <Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
            <Border x:Name='track' Width='34' Height='18' CornerRadius='9' Background='#2C323D' VerticalAlignment='Top' Margin='0,1,0,0'>
              <Ellipse x:Name='knob' Width='12' Height='12' Fill='#AEB6C2' HorizontalAlignment='Left' Margin='3,0,0,0'/>
            </Border>
            <ContentPresenter Grid.Column='1' Margin='10,0,0,0' VerticalAlignment='Center'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='track' Property='Background' Value='#4F8CFF'/>
              <Setter TargetName='knob' Property='Fill' Value='White'/>
              <Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/>
              <Setter TargetName='knob' Property='Margin' Value='0,0,3,0'/>
            </Trigger>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='track' Property='Opacity' Value='0.85'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Slider -->
  <Style x:Key='SliderLeft' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Grid Background='Transparent'><Border Height='4' CornerRadius='2' Background='#4F8CFF' VerticalAlignment='Center'/></Grid></ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='SliderRight' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Grid Background='Transparent'><Border Height='4' CornerRadius='2' Background='#2C323D' VerticalAlignment='Center'/></Grid></ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType='Slider'>
    <Setter Property='Height' Value='22'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='IsMoveToPointEnabled' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Slider'>
          <Track x:Name='PART_Track' VerticalAlignment='Center'>
            <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource SliderLeft}' Command='Slider.DecreaseLarge'/></Track.DecreaseRepeatButton>
            <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource SliderRight}' Command='Slider.IncreaseLarge'/></Track.IncreaseRepeatButton>
            <Track.Thumb>
              <Thumb>
                <Thumb.Template><ControlTemplate TargetType='Thumb'><Ellipse Width='16' Height='16' Fill='White' Stroke='#4F8CFF' StrokeThickness='2'/></ControlTemplate></Thumb.Template>
              </Thumb>
            </Track.Thumb>
          </Track>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Text inputs -->
  <Style TargetType='TextBox'>
    <Setter Property='Foreground' Value='#E8ECF1'/>
    <Setter Property='Background' Value='#11141A'/>
    <Setter Property='BorderBrush' Value='#2A2F3A'/>
    <Setter Property='CaretBrush' Value='#E8ECF1'/>
    <Setter Property='Padding' Value='8,6'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='8'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='PasswordBox'>
    <Setter Property='Foreground' Value='#E8ECF1'/>
    <Setter Property='Background' Value='#11141A'/>
    <Setter Property='BorderBrush' Value='#2A2F3A'/>
    <Setter Property='CaretBrush' Value='#E8ECF1'/>
    <Setter Property='Padding' Value='8,6'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='PasswordBox'>
          <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='8'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Thin scrollbars -->
  <Style x:Key='ScrollThumb' TargetType='Thumb'>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Thumb'><Border CornerRadius='4' Background='#3A4150'/></ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key='ScrollPage' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType='ScrollBar'>
    <Setter Property='Width' Value='10'/>
    <Setter Property='MinWidth' Value='10'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Track x:Name='PART_Track' IsDirectionReversed='True' Margin='2'>
            <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton>
            <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton>
            <Track.Thumb><Thumb Style='{StaticResource ScrollThumb}'/></Track.Thumb>
          </Track>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='Orientation' Value='Horizontal'>
        <Setter Property='Width' Value='Auto'/>
        <Setter Property='MinWidth' Value='0'/>
        <Setter Property='Height' Value='10'/>
        <Setter Property='Template'>
          <Setter.Value>
            <ControlTemplate TargetType='ScrollBar'>
              <Track x:Name='PART_Track' Margin='2'>
                <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageLeftCommand'/></Track.DecreaseRepeatButton>
                <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPage}' Command='ScrollBar.PageRightCommand'/></Track.IncreaseRepeatButton>
                <Track.Thumb><Thumb Style='{StaticResource ScrollThumb}'/></Track.Thumb>
              </Track>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Trigger>
    </Style.Triggers>
  </Style>

  <!-- Sidebar navigation (TabControl) -->
  <Style TargetType='TabControl'>
    <Setter Property='Background' Value='#0E1014'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TabControl'>
          <DockPanel Background='#0E1014'>
            <Border DockPanel.Dock='Left' Width='210' Background='#12151A' BorderBrush='#1F232B' BorderThickness='0,0,1,0'>
              <DockPanel>
                <StackPanel DockPanel.Dock='Top' Margin='20,22,16,22'>
                  <TextBlock Text='GhostCoach' FontSize='20' FontWeight='Bold'/>
                  <TextBlock Text='Sim racing coach' FontSize='12' Foreground='#9AA3AF' Margin='0,2,0,0'/>
                </StackPanel>
                <StackPanel IsItemsHost='True' Margin='10,0,10,0'/>
              </DockPanel>
            </Border>
            <ContentPresenter DockPanel.Dock='Top' Content='{TemplateBinding Tag}' Margin='12,18,12,0' HorizontalAlignment='Left'/>
            <ContentPresenter ContentSource='SelectedContent' Margin='12,6,12,12'/>
          </DockPanel>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='TabItem'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TabItem'>
          <Border x:Name='b' CornerRadius='8' Padding='14,10' Margin='0,2' Background='Transparent'>
            <DockPanel>
              <Border x:Name='bar' DockPanel.Dock='Left' Width='3' CornerRadius='2' Margin='0,0,12,0' Background='Transparent'/>
              <ContentPresenter ContentSource='Header' VerticalAlignment='Center'/>
            </DockPanel>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='#1A1E26'/></Trigger>
            <Trigger Property='IsSelected' Value='True'>
              <Setter TargetName='b' Property='Background' Value='#1F2430'/>
              <Setter TargetName='bar' Property='Background' Value='#4F8CFF'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <!-- Drop-down lists -->
  <Style x:Key='ComboToggle' TargetType='ToggleButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ToggleButton'>
      <Border x:Name='b' Background='#11141A' BorderBrush='#2A2F3A' BorderThickness='1' CornerRadius='8'>
        <Path HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,11,0' Data='M0,0 L4,4 L8,0' Stroke='#9AA3AF' StrokeThickness='1.5'/>
      </Border>
      <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='#4A5263'/></Trigger></ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='#E8ECF1'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBoxItem'>
      <Border x:Name='b' Background='Transparent' Padding='10,5'><ContentPresenter/></Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='b' Property='Background' Value='#252A34'/></Trigger>
        <Trigger Property='IsSelected' Value='True'><Setter TargetName='b' Property='Background' Value='#1F2B45'/></Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter TargetName='b' Property='Opacity' Value='0.4'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='#E8ECF1'/>
    <Setter Property='MinHeight' Value='32'/>
    <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBox'>
      <Grid>
        <ToggleButton Style='{StaticResource ComboToggle}' ClickMode='Press'
            IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'/>
        <ContentPresenter IsHitTestVisible='False' Margin='10,6,30,6' VerticalAlignment='Center'
            Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'/>
        <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False'>
          <Border Background='#191C23' BorderBrush='#343A46' BorderThickness='1' CornerRadius='8' Padding='0,4'
              MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}' MaxHeight='{TemplateBinding MaxDropDownHeight}'>
            <ScrollViewer><StackPanel IsItemsHost='True' KeyboardNavigation.DirectionalNavigation='Contained'/></ScrollViewer>
          </Border>
        </Popup>
      </Grid>
      <ControlTemplate.Triggers><Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger></ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
</ResourceDictionary>";

        /// For the selftest: the theme's XAML parses (its errors would otherwise only show at startup).
        internal static ResourceDictionary Parse() { return (ResourceDictionary)XamlReader.Parse(Xaml); }

        public static void Apply(Application app)
        {
            var dict = (ResourceDictionary)XamlReader.Parse(Xaml);
            // every wrapping paragraph in the app gets the same line spacing (1.5 x its font size),
            // unless it sets its own; single-line labels are left alone
            var tb = new Style(typeof(TextBlock));
            tb.Setters.Add(new Setter(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(0xE8, 0xEC, 0xF1))));
            var wrap = new Trigger { Property = TextBlock.TextWrappingProperty, Value = TextWrapping.Wrap };
            wrap.Setters.Add(new Setter(TextBlock.LineStackingStrategyProperty, LineStackingStrategy.BlockLineHeight));
            wrap.Setters.Add(new Setter(TextBlock.LineHeightProperty, new Binding("FontSize") { RelativeSource = RelativeSource.Self, Converter = new LineSpacing() }));
            tb.Triggers.Add(wrap);
            dict[typeof(TextBlock)] = tb;
            app.Resources.MergedDictionaries.Add(dict);
        }

        class LineSpacing : IValueConverter
        {
            public object Convert(object v, Type t, object p, CultureInfo c) { return v is double ? Math.Round((double)v * 1.5) : 20.0; }
            public object ConvertBack(object v, Type t, object p, CultureInfo c) { throw new NotSupportedException(); }
        }
    }
}
