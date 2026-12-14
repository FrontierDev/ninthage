using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Editor.WorldEditorV2.Data
{
    /// <summary>Owns GPU buffers for one canonical summit solve group.</summary>
    internal sealed class GpuSummitSolver : IDisposable
    {
        internal const string SHADER_PATH = "Assets/Shaders/WorldEditorV2SummitSolver.compute";
        private const int THREADS = 128;
        private const int BATCH_SIZE = 4;
        private const int MAX_INNER_STEPS = 512;
        private const double INNER_RELATIVE_TOLERANCE = 0.01d;

        internal sealed class Timings
        {
            internal double UploadSeconds, BatchSeconds, CorrectionReadSeconds;
            internal long Refinements, Batches, Dispatches;
        }

        private sealed class Level
        {
            internal int Width, Depth, Count;
            internal ComputeBuffer Coefficients, Mask, Rhs, Solution, Factor;
        }

        private static readonly string[] KERNELS =
        {
            "ClearVector", "CopyVector", "ResetPcgState", "InitializeCorrection",
            "WeightedLaplacian", "ApplyOperator", "SmoothLevel", "RestrictLevel",
            "ProlongLevel", "SolveCoarsest", "DotPartials", "ReducePartials",
            "InitializeDirection", "ComputeStep", "UpdateCorrectionResidual",
            "FinishIteration", "UpdateDirection"
        };

        private readonly ComputeShader _shader;
        private readonly Dictionary<string, int> _kernels = new();
        private readonly List<ComputeBuffer> _groupBuffers = new();
        private readonly List<ComputeBuffer> _levelBuffers = new();
        private readonly List<Level> _levels = new();
        private readonly Timings _timings;
        private readonly int _width, _depth, _count;
        private readonly float[] _transfer;
        private readonly ComputeBuffer _coefficients, _rhs, _correction, _residual, _direction;
        private readonly ComputeBuffer _preconditioned, _product, _laplacian, _partialA, _partialB;
        private readonly ComputeBuffer _scalars, _status;
        private CommandBuffer _batch, _single;
        private int _recordedDispatches, _batchDispatches, _singleDispatches;

        internal static string AdmissionError()
        {
            if (!SystemInfo.supportsComputeShaders) return "Compute shaders are not supported.";
            if (!SystemInfo.supportsAsyncGPUReadback) return "GPU readback is not supported.";
            if (SystemInfo.maxComputeWorkGroupSize < THREADS
                || SystemInfo.maxComputeWorkGroupSizeX < THREADS)
                return "GPU does not support 128-thread work groups.";
            return null;
        }

        internal GpuSummitSolver(SummitConstraintSolver.Operator op, Timings timings)
        {
            var admission = AdmissionError();
            if (admission != null) throw new InvalidOperationException(admission + " Select CPU reference explicitly.");
            _timings = timings;
            _width = op.Width;
            _depth = op.Depth;
            _count = op.Count;
            _transfer = new float[_count];
            _shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(SHADER_PATH);
            if (_shader == null) throw new InvalidOperationException("Summit solver compute shader is missing; complete #813.");
            try
            {
                foreach (var name in KERNELS)
                {
                    if (!_shader.HasKernel(name))
                        throw new InvalidOperationException("Missing summit solver kernel: " + name);
                    var kernel = _shader.FindKernel(name);
                    _shader.GetKernelThreadGroupSizes(kernel, out var x, out var y, out var z);
                    var scalar = name == "ResetPcgState" || name == "SolveCoarsest"
                        || name == "InitializeDirection" || name == "ComputeStep" || name == "FinishIteration";
                    if (x != (scalar ? 1u : (uint)THREADS) || y != 1u || z != 1u)
                        throw new InvalidOperationException("Unexpected thread group size: " + name);
                    _kernels.Add(name, kernel);
                }

                _coefficients = Allocate(_groupBuffers, _count, 16);
                _rhs = Allocate(_groupBuffers, _count, 4);
                _correction = Allocate(_groupBuffers, _count, 4);
                _residual = Allocate(_groupBuffers, _count, 4);
                _direction = Allocate(_groupBuffers, _count, 4);
                _preconditioned = Allocate(_groupBuffers, _count, 4);
                _product = Allocate(_groupBuffers, _count, 4);
                _laplacian = Allocate(_groupBuffers, _count, 8);
                _partialA = Allocate(_groupBuffers, Groups(_count), 8);
                _partialB = Allocate(_groupBuffers, Groups(_count), 8);
                _scalars = Allocate(_groupBuffers, 4, 4);
                _status = Allocate(_groupBuffers, 1, 4);

                var coefficients = new Vector4[_count];
                for (var i = 0; i < _count; i++)
                    coefficients[i] = new Vector4((float)op.OriginalEast(i), (float)op.OriginalNorth(i),
                        (float)op.Mass(i), (float)op.Curvature(i));
                Upload(_coefficients, coefficients);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static int Groups(int count) => (count + THREADS - 1) / THREADS;

        private static ComputeBuffer Allocate(List<ComputeBuffer> owner, int count, int stride)
        {
            var buffer = new ComputeBuffer(count, stride, ComputeBufferType.Structured);
            owner.Add(buffer);
            return buffer;
        }

        private void Upload(ComputeBuffer buffer, Array values)
        {
            var start = Stopwatch.GetTimestamp();
            buffer.SetData(values);
            _timings.UploadSeconds += SecondsSince(start);
        }

        private static double SecondsSince(long start)
            => (Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency;

        private void ReleaseLevels()
        {
            _batch?.Release();
            _single?.Release();
            _batch = _single = null;
            foreach (var buffer in _levelBuffers) buffer.Release();
            _levelBuffers.Clear();
            _levels.Clear();
        }

        public void Dispose()
        {
            // Every submitted batch has completed its own readback before
            // control returns to a cancellable progress callback.
            ReleaseLevels();
            foreach (var buffer in _groupBuffers) buffer.Release();
            _groupBuffers.Clear();
        }

        internal void PreparePass(SummitConstraintSolver.Multigrid hierarchy, Action<string> progress)
        {
            ReleaseLevels();
            for (var source = hierarchy.Fine; source != null; source = source.Coarse)
            {
                progress($"Upload multigrid level {_levels.Count + 1}/{hierarchy.Levels}");
                var level = new Level
                {
                    Width = source.Width, Depth = source.Depth, Count = source.Count,
                    Coefficients = Allocate(_levelBuffers, source.Count, 16),
                    Mask = Allocate(_levelBuffers, source.Count, 4),
                    Rhs = Allocate(_levelBuffers, source.Count, 4),
                    Solution = Allocate(_levelBuffers, source.Count, 4)
                };
                _levels.Add(level);
                var coefficients = new Vector4[source.Count];
                var mask = new uint[source.Count];
                for (var i = 0; i < source.Count; i++)
                {
                    coefficients[i] = new Vector4((float)source.East[i], (float)source.North[i],
                        (float)source.Diagonal[i], 0f);
                    mask[i] = source.Present[i];
                }
                Upload(level.Coefficients, coefficients);
                Upload(level.Mask, mask);
                if (source.Coarse == null)
                {
                    var factor = new float[checked(source.Count * source.Count)];
                    for (var i = 0; i < source.Count; i++)
                        for (var j = 0; j <= i; j++)
                            factor[i * source.Count + j] = (float)source.Factor[i * source.Count + j];
                    level.Factor = Allocate(_levelBuffers, factor.Length, 4);
                    Upload(level.Factor, factor);
                }
            }

        }

        private void RecordBatches(float threshold)
        {
            _single?.Release();
            _batch?.Release();
            _single = new CommandBuffer { name = "Summit GPU PCG iteration" };
            _batch = new CommandBuffer { name = "Summit GPU PCG batch" };
            _recordedDispatches = 0;
            _single.SetComputeFloatParam(_shader, "_InnerToleranceSquared", threshold);
            RecordIteration(_single);
            _singleDispatches = _recordedDispatches;
            _recordedDispatches = 0;
            _batch.SetComputeFloatParam(_shader, "_InnerToleranceSquared", threshold);
            for (var i = 0; i < BATCH_SIZE; i++) RecordIteration(_batch);
            _batchDispatches = _recordedDispatches;
        }

        private void Int(CommandBuffer cmd, string name, int value)
            => cmd.SetComputeIntParam(_shader, name, value);

        private void Dimensions(CommandBuffer cmd, int width, int depth)
        {
            Int(cmd, "_Width", width);
            Int(cmd, "_Depth", depth);
            Int(cmd, "_Count", checked(width * depth));
        }

        private void FineDimensions(CommandBuffer cmd) => Dimensions(cmd, _width, _depth);

        private void Dispatch(CommandBuffer cmd, string name, int groups,
            params (string Name, ComputeBuffer Buffer)[] bindings)
        {
            var kernel = _kernels[name];
            foreach (var binding in bindings)
                cmd.SetComputeBufferParam(_shader, kernel, binding.Name, binding.Buffer);
            cmd.DispatchCompute(_shader, kernel, groups, 1, 1);
            _recordedDispatches++;
        }

        private void Copy(CommandBuffer cmd, ComputeBuffer input, ComputeBuffer output)
        {
            FineDimensions(cmd);
            Dispatch(cmd, "CopyVector", Groups(_count), ("_Input", input),
                ("_Output", output), ("_Status", _status));
        }

        private void Smooth(CommandBuffer cmd, Level level, int colour)
        {
            Int(cmd, "_Colour", colour);
            Dispatch(cmd, "SmoothLevel", Groups(level.Count),
                ("_LevelCoefficients", level.Coefficients), ("_Present", level.Mask),
                ("_LevelRhs", level.Rhs), ("_LevelSolution", level.Solution), ("_Status", _status));
        }

        private void Cycle(CommandBuffer cmd, int index)
        {
            var level = _levels[index];
            Dimensions(cmd, level.Width, level.Depth);
            Dispatch(cmd, "ClearVector", Groups(level.Count), ("_Output", level.Solution));
            if (index == _levels.Count - 1)
            {
                Dispatch(cmd, "SolveCoarsest", 1, ("_CoarseFactor", level.Factor),
                    ("_LevelRhs", level.Rhs), ("_LevelSolution", level.Solution), ("_Status", _status));
                return;
            }

            Smooth(cmd, level, 0);
            Smooth(cmd, level, 1);
            Smooth(cmd, level, 0);
            Smooth(cmd, level, 1);
            var coarse = _levels[index + 1];
            Int(cmd, "_CoarseWidth", coarse.Width);
            Int(cmd, "_CoarseDepth", coarse.Depth);
            Dispatch(cmd, "RestrictLevel", Groups(coarse.Count),
                ("_LevelCoefficients", level.Coefficients), ("_Present", level.Mask),
                ("_LevelRhs", level.Rhs), ("_LevelSolutionIn", level.Solution),
                ("_CoarseRhs", coarse.Rhs), ("_Status", _status));
            Cycle(cmd, index + 1);
            Dimensions(cmd, level.Width, level.Depth);
            Int(cmd, "_CoarseWidth", coarse.Width);
            Dispatch(cmd, "ProlongLevel", Groups(level.Count),
                ("_Present", level.Mask), ("_CoarseSolution", coarse.Solution),
                ("_LevelSolution", level.Solution), ("_Status", _status));
            Smooth(cmd, level, 1);
            Smooth(cmd, level, 0);
            Smooth(cmd, level, 1);
            Smooth(cmd, level, 0);
        }

        private void Precondition(CommandBuffer cmd)
        {
            var fine = _levels[0];
            Copy(cmd, _residual, fine.Rhs);
            Cycle(cmd, 0);
            Copy(cmd, fine.Solution, fine.Rhs);
            Cycle(cmd, 0);
            Copy(cmd, fine.Solution, _preconditioned);
        }

        private ComputeBuffer Reduce(CommandBuffer cmd, ComputeBuffer a, ComputeBuffer b)
        {
            FineDimensions(cmd);
            var count = Groups(_count);
            var input = _partialA;
            var output = _partialB;
            Dispatch(cmd, "DotPartials", count, ("_DotA", a), ("_DotB", b),
                ("_PartialOut", input), ("_Status", _status));
            while (count > 1)
            {
                Int(cmd, "_ReductionCount", count);
                count = Groups(count);
                Dispatch(cmd, "ReducePartials", count, ("_PartialIn", input),
                    ("_PartialOut", output), ("_Status", _status));
                (input, output) = (output, input);
            }
            return input;
        }

        private void Direction(CommandBuffer cmd)
        {
            FineDimensions(cmd);
            Dispatch(cmd, "UpdateDirection", Groups(_count), ("_Free", _levels[0].Mask),
                ("_Preconditioned", _preconditioned), ("_Direction", _direction),
                ("_Scalars", _scalars), ("_Status", _status));
        }

        private void RecordInitial(CommandBuffer cmd, float threshold)
        {
            cmd.SetComputeFloatParam(_shader, "_InnerToleranceSquared", threshold);
            Dispatch(cmd, "ResetPcgState", 1, ("_Scalars", _scalars), ("_Status", _status));
            FineDimensions(cmd);
            Dispatch(cmd, "InitializeCorrection", Groups(_count),
                ("_Input", _rhs), ("_Free", _levels[0].Mask), ("_Correction", _correction),
                ("_Residual", _residual), ("_Direction", _direction));
            Precondition(cmd);
            var pair = Reduce(cmd, _residual, _preconditioned);
            Dispatch(cmd, "InitializeDirection", 1, ("_PartialIn", pair),
                ("_Scalars", _scalars), ("_Status", _status));
            Direction(cmd);
        }

        private void RecordIteration(CommandBuffer cmd)
        {
            FineDimensions(cmd);
            Dispatch(cmd, "WeightedLaplacian", Groups(_count),
                ("_OperatorCoefficients", _coefficients), ("_OperatorInput", _direction),
                ("_LaplacianOut", _laplacian), ("_Status", _status));
            Dispatch(cmd, "ApplyOperator", Groups(_count),
                ("_OperatorCoefficients", _coefficients), ("_OperatorInput", _direction),
                ("_LaplacianIn", _laplacian), ("_Free", _levels[0].Mask),
                ("_OperatorOutput", _product), ("_Status", _status));
            var pair = Reduce(cmd, _direction, _product);
            Dispatch(cmd, "ComputeStep", 1, ("_PartialIn", pair),
                ("_Scalars", _scalars), ("_Status", _status));
            FineDimensions(cmd);
            Dispatch(cmd, "UpdateCorrectionResidual", Groups(_count), ("_Free", _levels[0].Mask),
                ("_Correction", _correction), ("_Residual", _residual), ("_Direction", _direction),
                ("_Product", _product), ("_Scalars", _scalars), ("_Status", _status));
            Precondition(cmd);
            pair = Reduce(cmd, _residual, _preconditioned);
            Dispatch(cmd, "FinishIteration", 1, ("_PartialIn", pair),
                ("_Scalars", _scalars), ("_Status", _status));
            Direction(cmd);
        }

        private (uint Status, float NormSquared) ExecuteAndRead(CommandBuffer cmd, int dispatches)
        {
            var start = Stopwatch.GetTimestamp();
            Graphics.ExecuteCommandBuffer(cmd);
            var statusRequest = AsyncGPUReadback.Request(_status);
            var scalarRequest = AsyncGPUReadback.Request(_scalars);
            // Wait only on these requests at a bounded batch boundary, never
            // on each dispatch or iteration. Modal editor lifecycle is retained.
            statusRequest.WaitForCompletion();
            scalarRequest.WaitForCompletion();
            _timings.BatchSeconds += SecondsSince(start);
            _timings.Batches++;
            _timings.Dispatches += dispatches;
            if (statusRequest.hasError || scalarRequest.hasError)
                throw new InvalidOperationException("Summit GPU batch readback failed.");
            var status = statusRequest.GetData<uint>()[0];
            var norm = scalarRequest.GetData<float>()[3];
            if (status > 1u || !float.IsFinite(norm) || norm < 0f)
                throw new InvalidOperationException($"Summit GPU inner solve failed (status {status}, squared residual {norm:G6}).");
            return (status, norm);
        }

        internal int Refine(double[] residual, double norm, double[] displacement,
            byte[] fixedCell, byte[] active, int budget, Action<string> progress)
        {
            var scale = 0d;
            for (var i = 0; i < _count; i++) scale = Math.Max(scale, Math.Abs(residual[i]));
            if (!(scale > 0d) || !double.IsFinite(scale))
                throw new InvalidOperationException("Invalid CPU residual normalization.");
            for (var i = 0; i < _count; i++) _transfer[i] = (float)(residual[i] / scale);
            var normalizedNorm = norm / scale;
            var threshold = (float)(normalizedNorm * normalizedNorm
                * INNER_RELATIVE_TOLERANCE * INNER_RELATIVE_TOLERANCE);
            if (!(threshold > 0f) || !float.IsFinite(threshold))
                throw new InvalidOperationException("Invalid GPU inner tolerance.");
            Upload(_rhs, _transfer);
            RecordBatches(threshold);

            // The threshold is part of every recorded command stream, not
            // mutable implicit state inherited from another shader dispatch.
            var startCommands = new CommandBuffer { name = "Summit GPU correction initialization" };
            (uint Status, float NormSquared) state;
            try
            {
                _recordedDispatches = 0;
                RecordInitial(startCommands, threshold);
                state = ExecuteAndRead(startCommands, _recordedDispatches);
            }
            finally { startCommands.Release(); }

            var limit = Math.Min(MAX_INNER_STEPS, budget);
            var scheduled = 0;
            while (state.Status == 0u && scheduled < limit)
            {
                progress($"GPU inner steps {scheduled}/{limit}, normalized residual {Math.Sqrt(state.NormSquared):G5} / {Math.Sqrt(threshold):G5}");
                var step = limit - scheduled >= BATCH_SIZE ? BATCH_SIZE : 1;
                state = ExecuteAndRead(step == BATCH_SIZE ? _batch : _single,
                    step == BATCH_SIZE ? _batchDispatches : _singleDispatches);
                scheduled += step;
            }

            var start = Stopwatch.GetTimestamp();
            var request = AsyncGPUReadback.Request(_correction);
            request.WaitForCompletion();
            if (request.hasError) throw new InvalidOperationException("Summit GPU correction readback failed.");
            request.GetData<float>().CopyTo(_transfer);
            _timings.CorrectionReadSeconds += SecondsSince(start);
            for (var i = 0; i < _count; i++)
            {
                if (!float.IsFinite(_transfer[i]))
                    throw new InvalidOperationException("Nonfinite GPU correction.");
                if (fixedCell[i] != 0 || active[i] != 0)
                {
                    if (_transfer[i] != 0f)
                        throw new InvalidOperationException("GPU correction modified a fixed variable.");
                    continue;
                }
                if (!double.IsFinite(displacement[i] + scale * _transfer[i]))
                    throw new InvalidOperationException("Nonfinite refined displacement.");
            }
            for (var i = 0; i < _count; i++)
                if (fixedCell[i] == 0 && active[i] == 0) displacement[i] += scale * _transfer[i];
            _timings.Refinements++;
            return scheduled;
        }
    }
}
