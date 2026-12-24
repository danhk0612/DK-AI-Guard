param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'), [string]$Capture, [double]$Scale=1)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$assembly=[Reflection.Assembly]::LoadFile((Resolve-Path $Exe).Path)
# Never run Main, show a window or invoke a user action. Render a detached control tree only.
$form=[Activator]::CreateInstance($assembly.GetType('App'),$true)
function Get-Field([string]$Name) {
    $form.GetType().GetField($Name,[Reflection.BindingFlags]'NonPublic,Instance').GetValue($form)
}
function Get-Children($Parent) {
    foreach ($child in $Parent.Controls) {
        $child
        if ($child.HasChildren) { Get-Children $child }
    }
}
try {
    $layout=$form.Controls[0]
    $form.Controls.Remove($layout)
    $layout.Dock='None'
    $layout.BindingContext=[Windows.Forms.BindingContext]::new()
    $pages=Get-Field 'pages'
    if ($pages.Count -ne 7) { throw 'Page count' }
    $layout.CreateControl()
    if ($Scale -ne 1) {
        $layout.Scale([Drawing.SizeF]::new($Scale,$Scale))
        $layout.Font=[Drawing.Font]::new($form.Font.FontFamily,[single]($form.Font.Size*$Scale))
    }
    $scan=[SkillScan]::new()
    $sample='\\synthetic\share\'+('sample\'*40)+'SKILL.md'
    $review=$scan.GetType().GetMethod('Review')
    foreach ($n in 1..2400) { [void]$review.Invoke($scan,@($sample,"AI103 | $n | Synthetic review. Check origin.")) }
    $scan.texts=2400
    $show=$form.GetType().GetMethod('ShowResults',[Reflection.BindingFlags]'NonPublic,Instance')
    [void]$show.Invoke($form,@($scan,$null))
    $grid=Get-Field 'results'
    $filter=Get-Field 'filter'
    $pages[1].Visible=$true
    if ($grid.Rows.Count -ne 2400) { throw "Grid binding $($grid.Rows.Count)" }
    foreach ($term in "quote'","[","%","*","no-match") {
        $filter.Text=$term
        if ($grid.Rows.Count) {throw "Filter $term"}
    }
    $filter.Text='synthetic'
    if ($grid.Rows.Count -ne 2400) {throw 'Restore filter'}
    $grid.Sort($grid.Columns[0],[ComponentModel.ListSortDirection]::Ascending)
    $filter.Clear()
    $tools=Get-Field 'trialActions'
    $option=@(Get-Children $pages[6]|Where-Object {$_ -is [Windows.Forms.CheckBox] -and $_.AccessibleName -and $_.AutoSize})
    if($option.Count -ne 1 -or $option[0].Checked){throw 'Trial default'}
    foreach ($expanded in $false,$true){
    $option[0].Checked=$expanded
    foreach ($w in 1060,740) {
        $layout.Size=[Drawing.Size]::new(($w*$Scale), ($(if($w -eq 740){525}else{700})*$Scale))
        foreach ($i in 0..7) {
            (Get-Field 'scope').SelectedIndex=$(if($i -eq 7){1}else{0})
            foreach ($page in $pages) { $page.Visible=$false }
            $page=$pages[($i%7)]
            $page.Visible=$true
            $layout.PerformLayout()
            $page.PerformLayout()
            if($i -eq 3 -and $tools.Visible -ne $expanded){throw 'Trial display'}
            $bitmap=[Drawing.Bitmap]::new($layout.Width,$layout.Height)
            try {
                $layout.DrawToBitmap($bitmap,[Drawing.Rectangle]::new(0,0,$layout.Width,$layout.Height))
                if ($Capture) { $bitmap.Save((Join-Path $Capture "page-$i-$w.png"),[Drawing.Imaging.ImageFormat]::Png) }
            } finally { $bitmap.Dispose() }
            foreach ($c in (Get-Children $page)) {
                if (!$c.Visible) {continue}
                if ($c -is [Windows.Forms.NumericUpDown] -and $c.Margin.Vertical -gt $c.Height) {
                    throw "Excessive retention input margin $Scale $($c.Margin)"
                }
                if ($i -eq 6 -and $c.Parent -is [Windows.Forms.TableLayoutPanel] -and
                    $c.Parent.Parent -is [Windows.Forms.Panel] -and $c.Parent.Parent.AutoScroll) {
                    $scroll=$c.Parent.Parent
                    if ($c.Bottom -gt $c.Parent.Height+2 -or $c.Parent.Height -gt $scroll.DisplayRectangle.Height+2) {
                        throw "Unreachable settings row $w $Scale $($c.Bounds)"
                    }
                }
                if ($c -is [Windows.Forms.Button] -or $c -is [Windows.Forms.TextBox] -or $c -is [Windows.Forms.DataGridView] -or $c -is [Windows.Forms.ComboBox]) {
                    if (!$c.AccessibleName) { throw "Missing accessibility name $i" }
                    if ($c.Width -lt 10 -or $c.Height -lt 10 -or $c.Bottom -gt $c.Parent.ClientSize.Height+2 -or $c.Right -gt $c.Parent.ClientSize.Width+2) {
                        throw "Clipped $i $w $($c.AccessibleName) $($c.Bounds) $($c.Parent.ClientSize)"
                    }
                }
            }
        }
    }
    }
    $option[0].Checked=$false
    $form.GetType().GetMethod('ClearResults',[Reflection.BindingFlags]'NonPublic,Instance').Invoke($form,@('failed'))
    if ($grid.Rows.Count -or (Get-Field 'saveCopy').Enabled -or (Get-Field 'summary').Text -ne 'failed') { throw 'Stale scan results' }
    # Exercise the view's previous timestamp without changing the system clock.
    $flags=[Reflection.BindingFlags]'NonPublic,Instance'
    $form.GetType().GetField('includeExisting',$flags).SetValue($form,$true)
    $form.GetType().GetField('retentionDays',$flags).SetValue($form,1)
    $last=$form.GetType().GetField('lastRetentionCheck',$flags)
    $observe=$form.GetType().GetMethod('ObserveRetentionClock',$flags)
    $start=[DateTime]::UtcNow.AddDays(-4)
    $last.SetValue($form,$start)
    foreach($day in 1..4){[void]$observe.Invoke($form,@($start.AddDays($day)))}
    if($last.GetValue($form) -ne $start.AddDays(4)){throw 'Long tray clock'}
    [void]$observe.Invoke($form,@($start.AddDays(7)))
    if($last.GetValue($form) -ne $start.AddDays(4)){throw 'Unexpected clock jump'}
    $future=[DateTime]::UtcNow.AddMinutes(5)
    $last.SetValue($form,$future)
    [void]$observe.Invoke($form,@([DateTime]::UtcNow))
    $item=[VaultItem]::new()
    $item.GetType().GetProperty('CreatedUtc').SetValue($item,[DateTime]::UtcNow.AddDays(-1))
    $preview=$form.GetType().GetMethod('RetentionPreview',$flags)
    $warning=$preview.Invoke($form,@($item))
    if($last.GetValue($form) -ne $future){throw 'Clock rollback forgotten'}
    $last.SetValue($form,[DateTime]::UtcNow)
    if($warning -eq $preview.Invoke($form,@($item))){throw 'Rollback not indicated'}
    'PASS - 2400 rows, filter, sorting, detached layout, seven views, wide and compact, accessible names'
} finally {
    (Get-Field 'refresh').Dispose()
    (Get-Field 'tray').ContextMenuStrip.Dispose()
    (Get-Field 'tray').Dispose()
    $layout.Dispose()
    $form.Dispose()
}
