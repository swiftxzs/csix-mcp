# /// script
# requires-python = ">=3.10"
# dependencies = ["mcp>=1.9,<2", "comtypes>=1.4"]
# ///

import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
COMMON = os.path.abspath(os.path.join(HERE, '..', '..', 'common'))

# in the repository the shared modules live in common, in a packed bundle they sit next to this file

if os.path.isdir(COMMON):
    sys.path.insert(0, COMMON)

import csi_com

# stdout carries the MCP protocol, so the program header goes to stderr

print('\nCSiBridge MCP server', file=sys.stderr)
print('Based on csi-mcp by V.K. Papanikolaou (AUTh)', file=sys.stderr)

csi_com.setup('CSiBridge')

import csi_tools
from csi_com import invoke, run

# Bridge superstructure, substructure, rating and seismic design requests are configured via BridgeDesign.*
# and run in the GUI; their results can be read through DatabaseTables and Results.

DESIGN = {'concrete': ('DesignConcrete', 'StartDesign', 'Concrete Design'),
          'steel': ('DesignSteel', 'StartDesign', 'Steel Design'),
          'concrete_shell': ('DesignConcreteShell', 'StartDesign', 'Shell Design')}

# BridgeSuperCutForces / BridgeSuperCutLongitStress / BridgeSuperCutPrincStressWeb take CutIndex/PointIndex,
# so call them via call_api('Results.BridgeSuperCutForces', {...}) after reading api_doc.

ALIASES = {'base_react_centroid': 'BaseReactWithCentroid',
           'section_cut_analysis': 'SectionCutAnalysis',
           'section_cut_design': 'SectionCutDesign',
           'link_force': 'LinkForce',
           'link_deformation': 'LinkDeformation'}

SELFTEST = ['FrameObj.AddByCoord', 'DatabaseTables.GetTableForDisplayArray',
            'DatabaseTables.ApplyEditedTables', 'Analyze.GetCaseStatus',
            'Results.BaseReact', 'Results.ModalPeriod',
            'Results.BridgeSuperCutForces', 'Results.BridgeSuperCutLongitStress',
            'DesignConcrete.StartDesign', 'DesignSteel.StartDesign',
            'DesignConcreteShell.StartDesign',
            'BridgeDesign.GetCodeSuper', 'BridgeObj.GetNameList',
            'BridgeModeler_1.BridgeObject.GetNameList',
            'BridgeModeler_1.BridgeObject.Update',
            'BridgeModeler_1.LayoutLine.GetNameList',
            'BridgeModeler_1.Lane.GetNameList',
            'File.Save']

mcp = csi_tools.create('CSiBridge', DESIGN, ALIASES, '.bdb, .b2k, .$br')


def _safe_names(path):
    try:
        out = invoke(path)['outputs']
        for k, v in out.items():
            if isinstance(v, list):
                return v
    except Exception:
        pass
    return []


def _safe_code(path):
    try:
        out = invoke(path)['outputs']
        for v in out.values():
            if isinstance(v, str):
                return v
    except Exception:
        pass
    return None


@mcp.tool(description='Overview of bridge model components: bridge objects (with layout lines), layout lines, lanes, '
                      'and active bridge design/rating/seismic codes.')
async def bridge_summary() -> dict:

    def work():

        bridge_names = _safe_names('BridgeModeler_1.BridgeObject.GetNameList') or _safe_names('BridgeObj.GetNameList')
        bridges = []

        for name in bridge_names:
            info = {'name': name}
            try:
                ll = invoke('BridgeModeler_1.BridgeObject.GetLayoutLine', {'Name': name})['outputs']
                info['layout_line'] = next((v for v in ll.values() if isinstance(v, str)), None)
            except Exception:
                pass
            bridges.append(info)

        return {'bridge_objects': bridges,
                'layout_lines': _safe_names('BridgeModeler_1.LayoutLine.GetNameList'),
                'lanes': _safe_names('BridgeModeler_1.Lane.GetNameList'),
                'design_codes': {'superstructure': _safe_code('BridgeDesign.GetCodeSuper'),
                                 'substructure': _safe_code('BridgeDesign.GetCodeSubStructure'),
                                 'rating': _safe_code('BridgeDesign.GetCodeRating'),
                                 'seismic': _safe_code('BridgeDesign.GetCodeSeismic')}}

    return await run(work)


if len(sys.argv) == 2 and sys.argv[1] == '--selftest':
    csi_tools.selftest(SELFTEST)

elif len(sys.argv) == 1:
    mcp.run()

else:
    print('Usage : uv run --script csibridge_mcp.py [--selftest]', file=sys.stderr)
    sys.exit(1)
