"""Check calibrated nutrient budgets against the installed food and butchering assets."""
import argparse
import itertools
import json
import re
import zipfile
from pathlib import Path

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('mods', type=Path)
args = parser.parse_args()
root = Path(__file__).resolve().parents[1]
catalog = json.loads((root/'assets/vsslssmod/config/foods.json').read_text(encoding='utf-8'))
def food(code):
    return next(p for p in catalog['Foods'] if code in p['Codes'])
def amount(code, key, mass=None):
    p=food(code)
    return (p['PortionG'] if mass is None else mass)*p.get('Per100G',{}).get(key,p['MicroPer100G'].get(key,0))/100
def near(a,b):
    assert abs(a-b)<1e-7,(a,b)
def load_mod(z,name):
    text=z.read(name).decode('utf-8-sig')
    text=re.sub(r'//[^\r\n]*','',text)
    return json.loads(re.sub(r',\s*([}\]])',r'\1',text))

with zipfile.ZipFile(args.mods/'herbalinfusions_1.48.2.zip') as z:
    drinks=set()
    for entry in z.namelist():
        if not entry.startswith('assets/herbalinfusions/itemtypes/liquid/') or not entry.endswith('.json'):continue
        text=z.read(entry).decode('utf-8-sig')
        assert re.search(r'itemsPerLitre:\s*100\b',text)
        base=re.search(r'code:\s*"([^"]+)"',text)[1]
        groups=[json.loads(s) for s in re.findall(r'states:\s*(\[[^]]+\])',text)]
        for variants in itertools.product(*groups):
            code='herbalinfusions:'+'-'.join((base,*variants))
            matches=[p for p in catalog['Foods'] if any(code.startswith(c[:-1]) if c.endswith('*') else code==c for c in p['Codes'])]
            assert len(matches)==1 and len(matches[0]['MicroPer100G'])==9,code
            drinks.add(code)
    assert len(drinks)==419,len(drinks)
    near(amount('herbalinfusions:mustportion','carbohydrate',5000),amount('game:honeycomb','carbohydrate'))
    for kind,base in [('herbalale','wort'),('herbalmead','must'),('teawine','must')]:
        sugar=amount(f'herbalinfusions:{base}portion','carbohydrate',100)
        if kind=='teawine':sugar+=amount('herbalinfusions:teaportion-*','carbohydrate',100)
        product=food(f'herbalinfusions:{kind}portion-*')
        near(sugar,product['Per100G']['carbohydrate']+2*product['AlcoholGPer100G'])
    print('PASS Herbal Infusions drink families, volumes and fermentation budgets')

with zipfile.ZipFile(args.mods/'Butchering-1.14.3.zip') as z:
    offal=load_mod(z,'assets/butchering/itemtypes/resource/offal.json')
    assert offal['code']=='offal' and set(offal['variantgroups'][0]['states'])=={'clean','bloody'}
    wash=load_mod(z,'assets/butchering/recipes/barrel/cleanoffal.json')
    assert wash['sealHours']==24 and wash['ingredients'][0]['litres']==1
    assert wash['ingredients'][1]['quantity']==wash['output']['stackSize']==1
    clean=food('butchering:offal-clean')
    for key in clean['MicroPer100G'].keys() | clean['Per100G'].keys():
        near(amount('butchering:offal-bloody',key),amount('butchering:offal-clean',key))
    near(clean['PortionG'],50)
    near(amount('butchering:offal-clean','vitaminAUgRAE'),1242)
    print('PASS Butchering offal cleaning and vitamin A content')

with zipfile.ZipFile(args.mods/'Long-term food-0.7.3.zip') as z:
    # Resolve the shipped JSON pointers against the installed recipe version.
    patched={}
    for patch in json.loads((root/'assets/vsslssmod/patches/corn-oil.json').read_text()):
        path='assets/'+patch['file'].replace(':','/')
        if path not in patched: patched[path]=load_mod(z,path)
        node=patched[path]
        *keys,last=patch['path'].split('/')[1:]
        for key in keys: node=node[int(key) if isinstance(node,list) else key]
        assert patch['op']=='replace' and last in node
        node[last]=patch['value']
    press=patched['assets/pemmican/itemtypes/food/choppedvegetable.json']['attributesByType']['*-corn']['juiceableProperties']
    units=load_mod(z,'assets/pemmican/itemtypes/liquid/oil.json')['attributes']['waterTightContainerProps']['itemsPerLitre']
    oil=press['liquidStack']['code']
    assert press['pressedStack']['code']=='pemmican:pressedmash-corn'
    near(8*press['litresPerItem']*units,1)
    assert amount(oil,'fat',1000*food(oil)['Density']/units)<=8*amount('pemmican:choppedvegetable-corn','fat')
    for recipe in patched['assets/pemmican/recipes/cooking/chips.json']:
        potato,fat=recipe['ingredients'][:2]
        serving=recipe['cooksInto']['code']
        assert potato['minQuantity']==fat['minQuantity']==recipe['cooksInto']['quantity']
        input_code=potato['validStacks'][0]['code']
        fat_code=fat['validStacks'][0]['code']
        if fat_code==oil:
            near(fat['portionSizeLitres']*units,2)
            limit=amount(oil,'fat',1000*food(oil)['Density']*fat['portionSizeLitres'])
        else:
            assert fat_code=='game:fat-rendered'
            limit=amount(fat_code,'fat')
        extra=amount(serving,'fat')-amount(input_code,'fat')
        near(extra,16)
        assert extra<=limit
        for key in ['protein','carbohydrate','fiber']:near(amount(serving,key),amount(input_code,key))
    pack,unpack=load_mod(z,'assets/pemmican/recipes/grid/chips-pack.json')
    assert pack['ingredients']['P']['quantity']==unpack['output']['quantity']==5
    for key in food(serving)['MicroPer100G'].keys() | food(serving)['Per100G'].keys():
        near(amount(pack['output']['code'],key),5*amount(serving,key))
    print('PASS installed corn press, oil/tallow recipes and chip packaging')
    recipes=load_mod(z,'assets/pemmican/recipes/cooking/syrup.json')
    patches=json.loads((root/'assets/vsslssmod/patches/food-calibration.json').read_text())
    for patch in patches:
        index=int(patch['path'].split('/')[1])
        recipes[index]['cooksInto']['quantity']=patch['value']
    for r in recipes:
        ingredient=r['ingredients'][0]
        litres=ingredient['minQuantity']*ingredient['portionSizeLitres']
        source=ingredient['validStacks'][0]['code'];output=r['cooksInto']
        source_carbs=amount(source,'carbohydrate',litres*1000*food(source)['Density'])
        if output['code']=='pemmican:sugar':
            result=amount(output['code'],'carbohydrate')*output['quantity']
            assert 0 < result <= source_carbs,(r['code'],result,source_carbs)
        else:
            result=amount(output['code'],'carbohydrate',output['quantity']/100*1000*food(output['code'])['Density'])
            near(source_carbs,result)
    starch=load_mod(z,'assets/pemmican/recipes/barrel/starch.json')
    assert starch[0]['ingredients'][1]['quantity']==1 and starch[0]['output']['stackSize']==1
    assert starch[1]['ingredients'][1]['quantity']==1 and starch[1]['output']['litres']==5
    assert amount('pemmican:starch-dry','carbohydrate')<=amount('pemmican:sugargrind-potato','carbohydrate')
    near(amount('pemmican:starch-dry','carbohydrate'),amount('pemmican:starchwaterportion','carbohydrate',5000))
    dissolve=next(r for r in load_mod(z,'assets/pemmican/recipes/barrel/wort-brewing.json') if r['code']=='syrup-sugar')
    assert dissolve['ingredients'][1]['quantity']==1 and dissolve['output']['litres']==1
    near(amount('pemmican:sugar','carbohydrate'),amount('pemmican:syrup-sugar','carbohydrate',1040))

def check_serving(source,result,edible=1,exposure=1):
    before=food(source);after=food(result)
    retention={'vitaminAUgRAE':.8,'vitaminCMg':.5,'b1Mg':.7,'b6Mg':.8,'folateUgDFE':.7,'b12Ug':.8}
    for key in before['Per100G'].keys() | before['MicroPer100G'].keys():
        near(amount(result,key),amount(source,key)*edible*retention.get(key,1)**exposure)
    for key in ['SodiumMgPer100G','PotassiumMgPer100G']:
        near(before['PortionG']*before[key]*edible,after['PortionG']*after[key])
    if exposure>0:assert after['PortionG']<before['PortionG']

for veg in ['onion','carrot','pumpkin','turnip','cabbage','parsnip','bambooshoot']:
    check_serving('game:vegetable-'+veg,'reference:cooked-'+veg)
for veg in ['potato','corn']:
    for stage,edible,exposure in [('partbaked',1,.5),('perfect',1,1),('charred',.85,2)]:
        for family in ['cookedvegetable','roastvegetable','cookedchoppedvegetable']:
            check_serving(f'pemmican:vegetable-{veg}-raw',f'pemmican:{family}-{veg}-{stage}',edible,exposure)
check_serving('game:mushroom-*','reference:cooked-mushroom')
check_serving('primitivesurvival:fisheggs-raw-normal','primitivesurvival:fisheggscooked')
check_serving('primitivesurvival:crabmeat-raw','primitivesurvival:crabmeat-cooked')
check_serving('pemmican:choppedvegetable-corn','pemmican:flour-corn',exposure=0)
check_serving('pemmican:choppedvegetable-corn','pemmican:bread-corn-perfect')
for key in ['protein','carbohydrate','fat','calciumMg','ironMg','zincMg']:
    near(amount('game:honeycomb',key),amount('game:honeyportion',key,200*food('game:honeyportion')['Density']))
    near(amount('primitivesurvival:fisheggs-raw-normal',key),amount('primitivesurvival:caviar-*',key))
    for milk in ['game:curdledmilkportion','game:cottagecheeseportion']:
        near(amount(milk,key),amount('game:milkportion',key)*(.85 if key=='carbohydrate' else 1))
    for plant in ['aloe','healbulb']:
        juice='pemmican:medjuice-'+plant
        near(amount(juice,key,250),amount('pemmican:'+plant,key)*.8)
        assert amount('pemmican:medrefined-healbulb',key,500)<=amount(juice,key,1000)+1e-8
print('PASS cooked portions, mineral and vitamin retention, milling, honey, curds and plant juices')

for code in ['game:fruit-cherry','game:fruit-redapple','game:fruit-orange','game:fruit-pineapple','game:fruit-strawberry']:
    juice='game:juiceportion-'+('apple' if code.endswith('redapple') else code.split('-')[-1])
    mass=food(code)['PortionG']
    for key in food(code)['MicroPer100G'].keys() | food(code)['Per100G'].keys():
        assert amount(juice,key,mass*.7)<=amount(code,key)+1e-8,(juice,key)
print('PASS installed recipes: all syrup batch sizes, refined sugar, dissolution, potato starch, starch water, juice budgets')
