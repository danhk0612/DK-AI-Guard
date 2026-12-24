using System;
using System.Windows.Automation;
using System.Windows.Automation.Provider;
using System.Windows.Forms;

// Some WinForms HWNDs expose only a generic pane through the default UIA proxy.
// Leave MSAA and the built-in grid and combo box providers alone.
sealed class GuardAutomation : NativeWindow, IRawElementProviderSimple, IInvokeProvider, IToggleProvider, IValueProvider
{
    readonly Control control;
    readonly IntPtr hwnd;

    public static void Attach(Control c)
    {
        if (c is Button || c is CheckBox || c is TextBoxBase || c is ListBox)
        {
            // NativeWindow tracks handles weakly. Keep the provider alive until handle destruction.
            GuardAutomation active = null;
            c.HandleCreated += (s,e) => active = new GuardAutomation(c);
            c.HandleDestroyed += (s,e) => { GC.KeepAlive(active); active = null; };
            if (c.IsHandleCreated) active = new GuardAutomation(c);
            return;
        }
        foreach (Control child in c.Controls) Attach(child);
    }

    GuardAutomation(Control c)
    {
        control = c;
        hwnd = c.Handle;
        AssignHandle(hwnd);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x003D && m.LParam.ToInt64() == AutomationInteropProvider.RootObjectId)
            m.Result = AutomationInteropProvider.ReturnRawElementProvider(hwnd,m.WParam,m.LParam,this);
        else base.WndProc(ref m);
    }

    public ProviderOptions ProviderOptions => ProviderOptions.ServerSideProvider;
    public IRawElementProviderSimple HostRawElementProvider => AutomationInteropProvider.HostProviderFromHandle(hwnd);

    T Read<T>(Func<T> get)
    {
        if (control.IsDisposed || !control.IsHandleCreated) throw new ElementNotAvailableException();
        if (control.InvokeRequired) return (T)control.Invoke(new Func<T>(() => Read(get)));
        if (control.Handle != hwnd) throw new ElementNotAvailableException();
        return get();
    }

    public object GetPatternProvider(int id)
    {
        if (control is Button && id == InvokePatternIdentifiers.Pattern.Id) return this;
        if (control is CheckBox && id == TogglePatternIdentifiers.Pattern.Id) return this;
        if (control is TextBoxBase && id == ValuePatternIdentifiers.Pattern.Id) return this;
        return null;
    }

    public object GetPropertyValue(int id)
    {
        if (id == AutomationElementIdentifiers.ControlTypeProperty.Id)
            return control is Button ? ControlType.Button.Id : control is CheckBox ? ControlType.CheckBox.Id :
                control is ListBox ? ControlType.List.Id : ControlType.Edit.Id;
        if (id == AutomationElementIdentifiers.NameProperty.Id)
            return Read(() => control.AccessibleName ?? (control is ButtonBase ? control.Text.Replace("&","") : ""));
        if (id == AutomationElementIdentifiers.IsKeyboardFocusableProperty.Id) return Read(() => control.CanFocus);
        if (id == AutomationElementIdentifiers.HasKeyboardFocusProperty.Id) return Read(() => control.Focused);
        if (id == AutomationElementIdentifiers.IsEnabledProperty.Id) return Read(() => control.Enabled);
        return null;
    }

    void RequireEnabled()
    {
        if (!Read(() => control.Enabled && control.Visible)) throw new ElementNotEnabledException();
    }

    void IInvokeProvider.Invoke()
    {
        if (!(control is Button)) throw new InvalidOperationException();
        RequireEnabled();
        control.BeginInvoke(new Action(() => {
            if (!control.IsDisposed && control.IsHandleCreated && control.Handle == hwnd && control.CanSelect)
                ((Button)control).PerformClick();
        }));
    }

    ToggleState IToggleProvider.ToggleState => Read(() => ((CheckBox)control).Checked ? ToggleState.On : ToggleState.Off);
    void IToggleProvider.Toggle()
    {
        Read(() => {
            RequireEnabled();
            var box = (CheckBox)control;
            return box.Checked = !box.Checked;
        });
    }

    bool IValueProvider.IsReadOnly => Read(() => ((TextBoxBase)control).ReadOnly);
    string IValueProvider.Value => Read(() => control.Text);
    void IValueProvider.SetValue(string value)
    {
        Read(() => {
            RequireEnabled();
            var edit = (TextBoxBase)control;
            if (edit.ReadOnly || value == null || value.Length > edit.MaxLength)
                throw new InvalidOperationException();
            return edit.Text = value;
        });
    }
}
