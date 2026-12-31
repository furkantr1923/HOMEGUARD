#!/usr/bin/env python3
"""Görünüm şablonlarını (Views/*.view) XAML'e çevirir ve kullanılan simgeleri Lucide'den Icons.xaml'e aktarır.
Kısaltmalar: $T(metin) çeviri, $D(fırça) tema rengi, $S(stil), $B(yol) bağ, $V(yol) görünürlük, $N(yol) ters görünürlük, $C(komut) sayfa komutu."""
import re,sys,glob,os
import xml.etree.ElementTree as ET
root=os.path.join(os.path.dirname(__file__),'..','src','HomeGuard.Desktop')
def esc(s): return s.replace('&','&amp;').replace('"','&quot;').replace('<','&lt;').replace("'","\\'")
def page(m):
    vm,mode,title,sub,buttons=[x.strip() for x in m[1].split('|',4)]
    head=f'<DockPanel DockPanel.Dock="Top" Margin="0,0,0,18"><StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Center">{buttons}</StackPanel><StackPanel><TextBlock Text="{title}" Style="$S(H1)"/><TextBlock Text="{sub}" Style="$S(Hint)" TextWrapping="Wrap" Margin="0,3,20,0"/></StackPanel></DockPanel>'
    a='<ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="26,20,26,26">' if mode=='scroll' else '<DockPanel Margin="26,20,26,22">'
    return f'<DataTemplate DataType="{{x:Type vm:{vm}}}"><c:PageRoot>{a}{head}'
def dialog(m): return f'<DataTemplate DataType="{{x:Type vm:{m[1].strip()}}}"><c:PageRoot><StackPanel>'
OK='<StackPanel Orientation="Horizontal" HorizontalAlignment="Right" Margin="0,20,0,0"><Button Content="$T(Vazgeç)" Command="$B(CancelCommand)" Margin="0,0,9,0"/><Button Content="%s" Command="$B(OkCommand)" Style="$S(Primary)" IsDefault="True"/></StackPanel></StackPanel></c:PageRoot></DataTemplate>'
def expand(t):
    t=t.replace('<<endscroll>>','</StackPanel></ScrollViewer></c:PageRoot></DataTemplate>').replace('<<end>>','</DockPanel></c:PageRoot></DataTemplate>')
    t=re.sub(r'<<dialog (.*?)>>',dialog,t); t=re.sub(r'<<ok (.*?)>>',lambda m:OK%m[1],t).replace('<<close>>','<Button HorizontalAlignment="Right" Margin="0,18,0,0" Content="$T(Kapat)" Command="$B(CancelCommand)"/></StackPanel></c:PageRoot></DataTemplate>')
    t=re.sub(r'<<btn (\w+)\|([^|]*)\|(\w+)(?:\|(\w*))?>>',lambda m:f'<Button Style="$S({m[4] or "Ghost"})" i:Attach.Icon="{m[1]}" Content="{m[2]}" Command="$B({m[3]}Command)" Margin="8,0,0,0"/>',t)
    t=re.sub(r'<<row (\w+)\|([^|]*)\|(\w+)>>',lambda m:f'<Button Style="$S(RowButton)" i:Attach.Icon="{m[1]}" ToolTip="{m[2]}" AutomationProperties.Name="{m[2]}" Command="$C({m[3]}Command)" CommandParameter="{{Binding}}"/>',t)
    t=re.sub(r'<<f ([^|]*)\|(\w+(?:\.\w+)*)(?:\|(.*?))?>>',lambda m:f'<c:Field Label="$T({m[1]})" {m[3] or ""} Margin="0,0,10,10"><TextBox Text="{{Binding {m[2]}, UpdateSourceTrigger=PropertyChanged}}"/></c:Field>',t)
    t=re.sub(r'<<combo ([^|]*)\|(\w+)\|(\w+)(?:\|(.*?))?>>',lambda m:f'<c:Field Label="$T({m[1]})" {m[4] or ""} Margin="0,0,10,10"><ComboBox ItemsSource="$B({m[2]})" SelectedItem="$B({m[3]})" DisplayMemberPath="Name"/></c:Field>',t)
    t=re.sub(r'<<page (.*)>>[ ]*$',page,t,flags=re.M)
    t=re.sub(r'\$T\(((?:[^()]|\([^()]*\))*)\)',lambda m:"{i:T '%s'}"%esc(m[1]),t)
    for k,f in {'D':'{DynamicResource %s}','S':'{StaticResource %s}','V':'{Binding %s, Converter={i:Show}, FallbackValue=Collapsed}','N':'{Binding %s, Converter={i:Show}, ConverterParameter=not}','C':'{Binding DataContext.%s, RelativeSource={RelativeSource AncestorType=c:PageRoot}}','B':'{Binding %s}'}.items():
        t=re.sub(r'\$%s\(([^()]*)\)'%k,lambda m,f=f:f%m[1],t)
    return t
HEAD='<!-- tools/xaml.py tarafından üretildi; kaynak: %s -->\n<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:c="clr-namespace:HomeGuard.Desktop.Controls" xmlns:i="clr-namespace:HomeGuard.Desktop.Infrastructure" xmlns:vm="clr-namespace:HomeGuard.Desktop.ViewModels" xmlns:v="clr-namespace:HomeGuard.Desktop.Views">\n%s\n</ResourceDictionary>\n'
for f in glob.glob(root+'/Views/*.view'):
    s=open(f,encoding='utf8').read(); out=f[:-5]+'.xaml'; body=expand(s)
    open(out,'w',encoding='utf8').write(HEAD%(os.path.basename(f),body) if '<Window' not in s else body)
used=set()
for f in glob.glob(root+'/**/*.*',recursive=True):
    if '/obj/' in f or '/bin/' in f or f.endswith('Icons.xaml') or not f.endswith(('.cs','.xaml')): continue
    used|=set(re.findall(r'"([A-Z][A-Za-z0-9]+)"',open(f,encoding='utf8').read()))
used|=set(re.findall(r'"([A-Z][A-Za-z0-9]+)"',open(root+'/../HomeGuard.Core/IntegrationCatalog.cs',encoding='utf8').read()))
lu=sys.argv[1]; out=[]
def num(v): return float(v)
for name in sorted(used):
    k=re.sub(r'(?<!^)(?=[A-Z])','-',name).lower(); k=re.sub(r'(?<=[a-z])(\d)',r'-\1',k); p=f'{lu}/{k}.svg'
    alias={'circle-help':'circle-question-mark','file-chart-column':'file-chart-column'}
    if not os.path.exists(p): p=f'{lu}/{alias.get(k,k)}.svg'
    if not os.path.exists(p): continue
    d=[]
    for e in ET.parse(p).getroot():
        t=e.tag.split('}')[1]; g=lambda a,z=0:num(e.get(a,z))
        if t=='path': d.append(e.get('d'))
        elif t=='circle' or t=='ellipse':
            x,y=g('cx'),g('cy'); rx=g('r') or g('rx'); ry=g('r') or g('ry'); d.append(f'M{x-rx} {y}A{rx} {ry} 0 1 0 {x+rx} {y}A{rx} {ry} 0 1 0 {x-rx} {y}Z')
        elif t=='line': d.append(f"M{e.get('x1')} {e.get('y1')}L{e.get('x2')} {e.get('y2')}")
        elif t in('polyline','polygon'): d.append('M'+e.get('points')+('Z' if t=='polygon' else ''))
        elif t=='rect':
            x,y,w,h=g('x'),g('y'),g('width'),g('height'); r=g('rx') or g('ry'); d.append(f'M{x+r} {y}H{x+w-r}A{r} {r} 0 0 1 {x+w} {y+r}V{y+h-r}A{r} {r} 0 0 1 {x+w-r} {y+h}H{x+r}A{r} {r} 0 0 1 {x} {y+h-r}V{y+r}A{r} {r} 0 0 1 {x+r} {y}Z' if r else f'M{x} {y}H{x+w}V{y+h}H{x}Z')
    # first moveto of each subpath must be absolute once paths are joined
    N=r'(-?(?:\d+\.?\d*|\.\d+))'; d=[re.sub(r'^m','M',re.sub(r'^m\s*'+N+r'[\s,]*'+N+r'\s*(?=[-\d.])',r'M\1 \2l',x)) for x in d]; out.append(f'    <Geometry x:Key="Icon.{name}">{" ".join(d)}</Geometry>')
open(root+'/Themes/Icons.xaml','w').write('<!-- Lucide simgelerinden üretildi (ISC Lisansı, https://lucide.dev) -->\n<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">\n'+'\n'.join(out)+'\n</ResourceDictionary>\n')
print(len(out),'simge'); have={re.search(r'Icon\.(\w+)',o)[1] for o in out}
want=set()
for f in glob.glob(root+'/**/*.xaml',recursive=True):
    want|=set(re.findall(r'(?:Kind|Attach\.Icon|Icon)="([A-Z]\w+)"',open(f,encoding='utf8').read()))
print('eksik:',want-have)
