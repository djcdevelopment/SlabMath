"""SlabMath Python prototype and Intel Arrow Lake OpenVINO NPU engine."""

from .engines import EngineResult, compute_quantization_audit, run_numpy_fp64, run_numpy_int4, run_numpy_int8
from .export_results import result_to_xml_text, save_result_csv, save_result_json, save_result_xlsx, save_result_xml
from .io_specs import load_spec, normalize_spec, save_spec
from .io_specs_csv import spec_from_csv, spec_to_csv
from .io_specs_xlsx import spec_from_xlsx, spec_to_xlsx
from .io_specs_xml import spec_from_xml_text, spec_to_xml_text
from .npu_openvino import run_npu_raw_matmul, run_openvino_npu
from .projector import project_result_graph
from .slab_binary import load_slab, pack_int4, pack_slab_bytes, round_half_away, save_slab, unpack_int4, unpack_slab_bytes
from .stamper import StampedSlab, stamp_spec

__all__ = [
    "EngineResult",
    "StampedSlab",
    "compute_quantization_audit",
    "load_slab",
    "load_spec",
    "normalize_spec",
    "pack_int4",
    "pack_slab_bytes",
    "project_result_graph",
    "result_to_xml_text",
    "round_half_away",
    "run_npu_raw_matmul",
    "run_numpy_fp64",
    "run_numpy_int4",
    "run_numpy_int8",
    "run_openvino_npu",
    "save_result_csv",
    "save_result_json",
    "save_result_xlsx",
    "save_result_xml",
    "save_slab",
    "save_spec",
    "spec_from_csv",
    "spec_from_xlsx",
    "spec_from_xml_text",
    "spec_to_csv",
    "spec_to_xlsx",
    "spec_to_xml_text",
    "stamp_spec",
    "unpack_int4",
    "unpack_slab_bytes",
]
