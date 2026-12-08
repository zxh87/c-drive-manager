using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace DiskDesk {
    internal sealed class SpaceMap {
        internal sealed class Tile {
            internal Entry Entry;
            internal string Label;
            internal long Bytes;
            internal Rect Bounds;
        }
        static readonly Brush[] Palette={
            Brush("#42678A"),Brush("#456A76"),Brush("#5B6E8A"),Brush("#346A67"),
            Brush("#476F82"),Brush("#596D78"),Brush("#5E6375"),Brush("#3F5D6E")
        };
        readonly Style tileStyle;
        readonly Geometry folderGlyph, fileGlyph;
        readonly Canvas canvas;
        readonly TextBlock summary,empty;
        readonly Action<Entry> open;
        List<Tile> tiles=new List<Tile>();
        public SpaceMap(Canvas canvas,TextBlock summary,TextBlock empty,Action<Entry> open){
            this.canvas=canvas;this.summary=summary;this.empty=empty;this.open=open;
            tileStyle=(Style)canvas.FindResource("MapTileButton");
            folderGlyph=(Geometry)canvas.FindResource("FolderGlyph");
            fileGlyph=(Geometry)canvas.FindResource("FileGlyph");
            canvas.SizeChanged+=delegate{Draw();};
        }
        internal static List<Tile> Tiles(IEnumerable<Entry> entries){
            var ranked=entries.Where(row=>row.Size>0).OrderByDescending(row=>row.Size).ToArray();
            var result=ranked.Take(40).Select(row=>new Tile{Entry=row,Label=row.Name,Bytes=row.Size.Value}).ToList();
            if(ranked.Length>40)result.Add(new Tile{Label="其余 "+(ranked.Length-40)+" 项",Bytes=ranked.Skip(40).Sum(row=>row.Size.Value)});
            return result.OrderByDescending(tile=>tile.Bytes).ToList();
        }
        internal static void Layout(IList<Tile> tiles,double width,double height){
            foreach(var tile in tiles)tile.Bounds=Rect.Empty;
            if(tiles.Count==0 || width<=0 || height<=0)return;
            double scale=width*height/tiles.Sum(t=>(double)t.Bytes);
            double left=0,top=0;
            int first=0;
            while(first<tiles.Count && width>0 && height>0){
                bool vertical=width>=height;
                double edge=vertical?height:width;
                double firstArea=tiles[first].Bytes*scale;
                double total=firstArea;
                int end=first+1;
                while(end<tiles.Count){
                    double next=tiles[end].Bytes*scale;
                    if(Aspect(edge,total+next,firstArea,next)>Aspect(edge,total,firstArea,tiles[end-1].Bytes*scale))break;
                    total+=next;end++;
                }
                double strip=Math.Min(vertical?width:height,total/edge);
                double along=0;
                for(int i=first;i<end;i++){
                    double extent=i==end-1?edge-along:Math.Min(edge-along,edge*tiles[i].Bytes*scale/total);
                    extent=Math.Max(0,extent);
                    tiles[i].Bounds=vertical?new Rect(left,top+along,strip,extent):new Rect(left+along,top,extent,strip);
                    along+=extent;
                }
                if(vertical){left+=strip;width-=strip;}else {top+=strip;height-=strip;}
                first=end;
            }
        }
        static double Aspect(double edge,double sum,double largest,double smallest){
            double ratio=edge/sum;
            return Math.Max(largest*ratio*ratio,1/(smallest*ratio*ratio));
        }
        internal void Show(IEnumerable<Entry> entries,uint total,bool loading){
            var rows=entries.ToArray();
            tiles=Tiles(rows);
            empty.Text=loading?"正在读取排行…":"当前目录没有已知大小的项目";
            empty.Visibility=tiles.Count==0?Visibility.Visible:Visibility.Collapsed;
            summary.Text=rows.Length==0?String.Empty:
                "已显示 "+rows.Length+" / "+total+" 项 · 面积按已知逻辑大小计算";
            Draw();
        }
        void Draw(){
            canvas.Children.Clear();
            Layout(tiles,canvas.ActualWidth,canvas.ActualHeight);
            int color=0;
            foreach(var tile in tiles){
                var bounds=tile.Bounds;
                if(bounds.IsEmpty || bounds.Width<=0 || bounds.Height<=0)continue;
                var entry=tile.Entry;
                string size=entry==null?Format.Bytes(tile.Bytes):entry.SizeLabel;
                var label=new StackPanel();
                if(bounds.Width>=65 && bounds.Height>=23){
                    var title=new DockPanel();
                    if(entry!=null && bounds.Width>=104){
                        var icon=new System.Windows.Shapes.Path{Data=entry.Folder?folderGlyph:fileGlyph,
                            Stroke=Brushes.White,StrokeThickness=1.3,Width=16,Height=16,
                            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,5,0)};
                        DockPanel.SetDock(icon,Dock.Left);
                        title.Children.Add(icon);
                    }
                    title.Children.Add(new TextBlock{Text=tile.Label,TextTrimming=TextTrimming.CharacterEllipsis,
                        Foreground=Brushes.White,FontWeight=FontWeights.SemiBold,FontSize=bounds.Width>=210 && bounds.Height>=96?16:12});
                    label.Children.Add(title);
                    if(bounds.Height>=47)label.Children.Add(new TextBlock{Text=size,Foreground=Brushes.White,Margin=new Thickness(0,4,0,0)});
                }
                var button=new Button{Content=label,Width=bounds.Width,Height=bounds.Height,Style=tileStyle,
                    Padding=bounds.Height<40?new Thickness(5,2,5,2):new Thickness(9,7,9,7),
                    Background=Palette[color++%Palette.Length],ClipToBounds=true,
                    ToolTip=(entry==null?tile.Label:entry.FullPath)+" · "+size};
                AutomationProperties.SetName(button,tile.Label+" "+size);
                button.Click+=delegate{open(entry);};
                Canvas.SetLeft(button,bounds.Left);Canvas.SetTop(button,bounds.Top);
                canvas.Children.Add(button);
            }
        }
        static Brush Brush(string hex){
            var brush=(SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            brush.Freeze();
            return brush;
        }
    }
}
