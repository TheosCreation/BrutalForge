"""One-time migration of imported HUD artwork and authored menu layouts to one native UI manager.
Do not rerun over edited prefabs; use --output to review a fresh migration elsewhere.
"""
from pathlib import Path
import xml.etree.ElementTree as E
import argparse
root=Path(__file__).resolve().parents[1]
args=argparse.ArgumentParser();args.add_argument('--output',default=str(root/'Games/YoureHereAgain/Assets/Game/UI/Prefabs'));out=Path(args.parse_args().output);out.mkdir(parents=True,exist_ok=True)
shared=root/'Games/YoureHereAgain/Assets/Game/Shared'
def comp(node,kind,**props):
 component_kind=kind
 c=E.SubElement(node,'component',type='Engine.UI.'+kind)
 for key,value in props.items():
  was_bool=isinstance(value,bool)
  if was_bool:value=str(value).lower()
  kind='bool' if was_bool else 'float' if isinstance(value,(int,float)) else 'color' if key in ('color','lineColor') else 'vector2' if key in ('from','to') else 'string'
  serialized_key='items' if component_kind=='Repeater' and key=='source' else key
  serialized_type='list' if component_kind=='Repeater' and key=='source' else kind
  prop=E.SubElement(c,'property',name=serialized_key,type=serialized_type)
  if key=='sprite' and str(value).startswith('GlobalObject'):prop.set('ref',str(value))
  else:prop.text=str(value)
 return c
def node(parent,id,x,y,w,h,kind=None,**props):
 n=E.SubElement(parent,'entity',id=id,name=id.replace('-',' ').title(),active='true')
 E.SubElement(n,'transform',position='0 0 0',rotation='0 0 0 1',scale='1 1 1')
 E.SubElement(n,'rect-transform',anchorMin='0 1',anchorMax='0 1',pivot='0 1',position=f'{x:g} {-y:g}',sizeDelta=f'{w:g} {h:g}')
 if kind:comp(n,kind,**props)
 return n
def prefab(name):
 doc=E.Element('prefab',version='1',name=name)
 canvas=node(doc,'canvas',0,0,1920,1080)
 E.SubElement(canvas,'component',type='Engine.Canvas')
 return doc,canvas
def save(doc,name):
 E.indent(doc);E.ElementTree(doc).write(out/(name+'.prefab.xml'),encoding='utf-8',xml_declaration=True)
def text(parent,id,label,x,y,w=1000,h=70,size=48,center=False,**props):return node(parent,id,x,y,w,h,'Text',text=label,fontSize=size,alignment=props.pop('alignment','center' if center else 'left'),**props)
def button(parent,id,label,x,y,w=640,h=78,size=59,action=None,**props):return node(parent,id,x,y,w,h,'Button',text=label,fontSize=size,action=action or id,**props)
def bind(n,**props):comp(n,'Binding',**props)
def preview(n,**props):comp(n,'Preview',**props)
def panel(parent,id,x,y,w,h,**props):return node(parent,id,x,y,w,h,'Panel',color=props.pop('color','0 0 0 .92'),**props)
def page(name,caption=None,scroll=0):
 doc,canvas=prefab(name)
 if name!='Levels':node(canvas,'backdrop',0,0,1920,1080,'Scanlines',color='.02 .07 .12 .33',lineColor='.82 .9 1 .11',spacing=22,thickness=4)
 text(canvas,'caption',caption or name,42,55,1800,120,100)
 if scroll:
  body=node(canvas,'scroll',42,182,1770,780,'ScrollView',contentHeight=scroll,wheelSpeed=100)
  node(canvas,'scrollbar',1815,193,42,760,'ScrollBar',target='scroll',padding=6,minimumHandle=15,thickness=3,color='1 1 1 1')
 else:body=canvas
 back=button(canvas,'back','',800,980,320,85,58,action='back')
 node(back,'back-prompt',50,15,250,65,'RichText',text='<sprite name="{backSprite}"> Back',fontSize=48)
 preview(canvas,backSprite='Key_Escape')
 return doc,canvas,body
def reset(parent,id,x,y,action):
 r=button(parent,id,'',x,y,48,48,32,action=action,border=True)
 for i,(start,end) in enumerate([('15 13','33 13'),('33 13','33 33'),('33 33','15 33'),('15 13','22 6'),('15 13','22 20')]):node(r,id+'-line-'+str(i),0,0,48,48,'Line',**{'from':start,'to':end,'thickness':3,'color':'1 1 1 1'})
 return r
def row(parent,id,label,y,kind,default=False,min=0,max=1,percent=True):
 r=panel(parent,id,0,y,1755,100)
 text(r,id+'-label',label,13,20,520,75,57)
 if kind=='toggle':node(r,id+'-value',1495,20,58,62,'Toggle',binding=id,default=default,fontSize=48)
 else:
  node(r,id+'-value',558,30,575,42,'Slider',binding=id,default=default,min=min,max=max,fontSize=32,color='1 1 1 1')
  text(r,id+'-number','{'+id+(':P0}' if percent else ':0}'),1200,27,250,60,44,True,chromatic=False)
 reset(r,id+'-reset',1578,24,'reset:'+id+':'+str(default).lower())
# HUD uses imported art but all transforms and styling now live in this native asset.
doc,canvas=prefab('Gameplay HUD')
hud=E.parse(next(shared.glob('WorldSpacePlayerHud_*.xml'))).getroot()
def find(name):return next(e for e in hud.iter('entity') if e.get('name')==name)
def rect(e):
 r=e.find('uiRect');sx=1920/float(r.get('canvasWidth'));sy=1080/float(r.get('canvasHeight'));return float(r.get('x'))*sx,1080-(float(r.get('y'))+float(r.get('height')))*sy,float(r.get('width'))*sx,float(r.get('height'))*sy
def sprite(e):
 return next((f.get('ref','') for c in e.findall('component') if c.get('type')=='Engine.UI.Image' for f in c if f.get('name')=='m_Sprite'),'')
def art(e,id,parent=canvas,**props):return node(parent,id,*rect(e),'Image',sprite=sprite(e),**props)
health=find('Health');art(next(e for e in health if e.tag=='entity' and e.get('name')=='Background'),'health-background')
bar=find('HealthBar');x,y,w,h=rect(bar);panel(canvas,'health-empty',x,y,w,h,color='.255 0 0 1');node(canvas,'health-fill',x,y,w,h,'ProgressBar',binding='healthFraction',preview=1,segments=30,color='1 0 0 1');node(canvas,'health-outline',x,y,w,h,'Outline',color='1 1 .82 1',thickness=2)
label=next(e for e in health.iter('entity') if e.get('name')=='Health' and not e.findall('entity'));x,y,w,h=rect(label);text(canvas,'health-label','Health',x,y,w,h,h*.85,color='.75 0 0 1',chromatic=False);text(canvas,'health-number','{health:0}',x+w-60,y,60,h,h*.85,color='.75 0 0 1',chromatic=False,alignment='right')
preview(canvas,currentNumber=1,nextNumber=2,previousNumber=3,health=100,healthFraction=1,grappleVisible=True,grappleReady=True,weaponsVisible=True,sideWeapons=True,speedrun=False,time='0:00.000',speed=0)
for name,offset,key in [('GunIconBoxPrev',-1,'previous'),('GunIconBoxNext',1,'next'),('GunIconBoxCurrent',0,'current')]:
 box=find(name);group=node(canvas,key+'-weapon',0,0,1920,1080);bind(group,visible='weaponsVisible' if offset==0 else 'sideWeapons');art(box,key+'-frame',group,color='1 1 1 1' if offset==0 else '.59 .59 .59 1')
 icon=next(e for e in box.findall('entity') if sprite(e));art(icon,key+'-icon',group,binding=key+'Icon',color='1 1 1 1' if offset==0 else '.59 .59 .59 1')
 number=next(e for e in box.findall('entity') if e.get('name')=='GunIconNumber');x,y,w,h=rect(number);panel(group,key+'-number-background',x,y,w*.8,h,color='0 0 0 .82');text(group,key+'-number','{'+key+'Number}',x,y,w,h,h*.65,True)
cross=E.parse(next(shared.glob('Crosshair_*.xml'))).getroot();crossid=next(f.get('ref') for c in cross.iter('component') if c.get('type')=='Engine.UI.RawImage' for f in c if f.get('name')=='m_Texture');node(canvas,'crosshair',949.5,529.5,21,21,'Image',sprite=crossid)
player=E.parse(next(shared.glob('PlayerHud_*.xml'))).getroot();data=next(c for c in player.iter('component') if c.get('type')=='PlayerHud');frames=[f.get('ref') for f in data if f.get('name','').startswith('grappleAnimationFrames.Array.data[')]
grapple=node(canvas,'grapple-indicator',893.5,551,133,133,'AnimatedImage',frames=' '.join(frames),binding='grappleReady');bind(grapple,visible='grappleVisible')
for id,label,yy in [('time','Time: {time}',246),('speed','Speed: {speed:0.00}',296)]:bind(text(canvas,id,label,28,yy,800,48,34),visible='speedrun')
save(doc,'GameplayHud')
# Navigation pages.
for name,caption in [('Options','Options'),('Pause','Pause'),('Death','You died'),('Results','Level complete'),('BugReport','Bug Report'),('DeleteSave','Delete Save'),('Workshop','Workshop'),('Bonus','Bonus')]:
 doc,c,b=page(name,caption)
 if name=='Options':
  button(c,'reset-all','Reset All Options',76,200,380,65,34)
  for i,label in enumerate(['General','Controls','Graphics','Audio']):button(c,label.lower(),label,640,270+i*165)
 if name in ('Pause','Death'):
  if name=='Pause':button(c,'resume','Resume',640,260,size=77.55)
  for id,label,y,size in [('restart','Restart level',380,77.55),('checkpoint','Restart from checkpoint',500,52),('pause-options','Options',620,77.55),('main','Main menu',740,77.55)]:
   n=button(c,id,label,640,y,size=size)
   if id=='checkpoint':bind(n,enabled='hasCheckpoint')
 if name=='Results':
  text(c,'stats','Time {seconds:0.000}s   Restarts {restarts}',240,300,1440,70,48,True)
  bind(button(c,'next','Next level',640,480,size=77.55),visible='hasNext')
  button(c,'retry','Restart',640,600,size=77.55);button(c,'results-main','Main menu',640,720,size=77.55)
 if name=='BugReport':text(c,'description',"Describe the issue in the game's Discord bug-report channel.",240,450,1440,70,38,True);button(c,'bug-discord','Open Discord',640,580,size=52)
 if name=='DeleteSave':
  text(c,'confirmation','Delete slot {deleteSlot}? This removes its progress.',240,350,1440,70,52,True);button(c,'confirm-delete','Delete Save',640,520,size=56);button(c,'cancel-delete','Cancel',640,650,size=56)
 preview(c,seconds=12.345,restarts=2,hasNext=True,hasCheckpoint=True,deleteSlot=1);save(doc,name)
# Settings pages: control geometry is child entities, not embedded drawing code.
doc,c,b=page('General',scroll=1180)
text(b,'accessibility','Accessibility',6,13,size=51);panel(b,'language-bg',0,103,1755,100);text(b,'language','Language',13,123,size=49);text(b,'language-value','English (en)',1328,138,350,60,32)
text(b,'gameplay','Gameplay',6,243,size=51)
for id,label,y,default in [('auto','AutoRespawn',333,False),('speedrun','Toggle Speedrun Info On By Default',443,False),('weapon','Toggle Weapon Visibility',553,True),('hud','HUD',763,True)]:row(b,id,label,y,'toggle',default)
text(b,'camera','Camera/Screen',6,678,size=51);row(b,'fov','Field Of View',873,'slider',85,60,120,False);save(doc,'General')
doc,c,b=page('Graphics',scroll=1010);text(b,'display','Display',6,13,size=51)
for id,label,y in [('vsync','VSync',103),('ps1','PS1 Effects',213),('textures','Textures',323),('lighting','Lighting',433)]:row(b,id,label,y,'toggle',True)
text(b,'controller','Controller',6,563,size=51);row(b,'deadzone','Stick Dead Zone',653,'slider',.15,.05,.5);row(b,'pad-look','Controller Look Speed',763,'slider',180,45,360,False);save(doc,'Graphics')
doc,c,b=page('Audio',scroll=760);text(b,'volume','Volume Control',6,13,size=51)
for id,label,y in [('master','Master',103),('sfx','Sfx',213),('music','Music',323)]:row(b,id,label,y,'slider',1)
save(doc,'Audio')
doc,c,b=page('Controls',scroll=1900);text(b,'look','LOOK AND VIEW',6,13,size=51)
for id,label,y,default,minimum,maximum,percent in [('sensitivity','SENSITIVITY',103,30,1,100,False),('smoothing','LOOK SMOOTHING',213,0,0,1,True)]:row(b,id,label,y,'slider',default,minimum,maximum,percent)
row(b,'invertx','INVERT X AXIS',323,'toggle',False);row(b,'inverty','INVERT Y AXIS',433,'toggle',False);text(b,'movement','MOVEMENT REBINDING',6,568,size=51)
repeat=node(b,'bindings',0,663,1755,118,'Repeater',source='bindings',columns=1,stepY=138,previewCount=3);r=panel(repeat,'binding-row',0,0,1755,118);text(r,'binding-action','{action}',13,30,580,70,47);button(r,'add-binding','ADD',1398,32,130,60,32,action='add:{action}',border=True);reset(r,'reset-binding',1578,32,'resetbind:{action}')
repeat=node(r,'binding-values',608,32,250,60,'Repeater',source='keys',columns=3,stepX=250,stepY=60,previewCount=1);button(repeat,'remove-binding','{label} x',0,0,240,60,28,action='remove:{action}:{bindingIndex}',border=True)
modal=panel(c,'binding-modal',300,380,1320,280,color='0 0 0 .98',rounding=18);bind(modal,visible='waitingForBinding');text(modal,'binding-instruction','{bindingInstruction}',0,50,1320,70,48,True);text(modal,'binding-progress','{bindingProgress}   ESC: cancel',0,160,1320,70,36,True)
preview(c,action='Jump',label='Space',waitingForBinding=False);save(doc,'Controls')
# Dynamic lists use prefab child templates. C# supplies rows, never card geometry.
doc,c,b=page('Saves','Save Slots');repeat=node(b,'slots',180,240,1560,180,'Repeater',source='slots',stepY=210,previewCount=3);r=panel(repeat,'slot-background',0,0,1560,180,rounding=12);button(r,'select-slot','Slot {slotNumber}  {slotState}{slotSelected}',30,20,1200,130,56,action='slot:{slot}');bind(button(r,'delete-slot','Delete',1260,45,260,80,38,action='delete:{slot}',border=True),visible='slotExists');preview(c,slotNumber=1,slotState='Continue',slotSelected='',slotExists=True);save(doc,'Saves')
doc,c,b=page('Levels','Level Select',scroll='auto');groups=node(b,'groups',0,13,1770,110,'Repeater',source='groups',variableHeight=True,previewCount=1);text(groups,'group-label','{groupName}',0,0,1770,110,86,True);cards=node(groups,'cards',8,110,560,555,'Repeater',source='levels',columns=3,stepX=592,stepY=580,previewCount=3);card=panel(cards,'card',0,0,560,555,color='0 0 0 1',rounding=30)
bind(button(card,'level-title','{levelTitle}',8,12,544,75,52,action='level:{levelIndex}',autoSize=True),enabled='unlocked');bind(button(card,'level-play','',100,100,110,110,38,action='level:{levelIndex}',border=True),enabled='unlocked');node(card,'collectable',110,110,90,90,'Image',binding='collectableIcon');node(card,'prank-box',345,100,110,110,'Outline',color='1 1 1 1',thickness=8,rounding=22);text(card,'prank','P',345,110,110,100,85,True,color='1 0 .9 1',chromatic=False);text(card,'any','Any%',0,240,280,60,40,True);text(card,'rank','PRank',280,240,280,60,40,True);bind(text(card,'best','Best {best:0.000}s',0,345,560,60,35,True),visible='hasBest')
preview(c,levelTitle='Basic Movement',groupName='Tutorial',levelsHeight=1200,unlocked=True,hasBest=True,best=12.345);save(doc,'Levels')
page_names=['Levels','Bonus','Options','Pause','Death','Results','Workshop','BugReport','General','Controls','Graphics','Audio','Saves','DeleteSave']
manifest=E.Element('ui-prefabs',version='1',manager='UI/Prefabs/Managers/UiManager.prefab.xml',hud='player-hud')
for name in page_names:E.SubElement(manifest,'page',id=name,entity='page-'+''.join(('-'+c.lower() if c.isupper() else c) for c in name).lstrip('-'))
manager=E.Element('prefab',version='1',name='UI Manager')
container=E.SubElement(manager,'entity',id='ui-manager',name='UiManager',active='true')
E.SubElement(container,'transform',position='0 0 0',rotation='0 0 0 1',scale='1 1 1')
E.SubElement(container,'rect-transform',anchorMin='0 1',anchorMax='0 1',pivot='0 1',position='0 0',sizeDelta='1920 1080')
E.SubElement(container,'component',type='Engine.Canvas')
sources=[('player-hud','GameplayHud.prefab.xml','Player HUD')]+[(entry.get('entity'),name+'.prefab.xml',name) for entry,name in zip(manifest.findall('page'),page_names)]
for entity_id,filename,title in sources:
 page=E.parse(out/filename).getroot().find('entity')
 if page is None:raise ValueError(f'{filename} has no root entity')
 id_map={entity.get('id'):entity_id+'-'+entity.get('id') for entity in page.iter('entity') if entity.get('id')}
 for entity in page.iter('entity'):
  if entity.get('id') in id_map:entity.set('id',id_map[entity.get('id')])
  if entity is page:
   entity.set('id',entity_id);entity.set('name',title);entity.set('active',str(entity_id=='page-levels').lower())
 for prop in page.iter('property'):
  if prop.get('name')=='target' and prop.text in id_map:prop.text=id_map[prop.text]
 container.append(page)
manager_dir=out/'Managers';manager_dir.mkdir(exist_ok=True)
E.indent(manager);E.ElementTree(manager).write(manager_dir/'UiManager.prefab.xml',encoding='utf-8',xml_declaration=True)
for _,filename,_ in sources:(out/filename).unlink()
E.indent(manifest);E.ElementTree(manifest).write(out.parent/'ui-prefabs.xml',encoding='utf-8',xml_declaration=True)
print('Migrated HUD and 14 menu pages into one UI manager prefab at',out)
