using System;
using System.Collections.Generic;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Base;
using SketchCommandSet.Services.Alignment;

namespace SketchCommandSet.Commands.Alignment
{
    /// <summary>
    /// Aligns straight sketch edges onto nearby parallel wall faces. Matched edges are translated
    /// perpendicular onto the face and the loop is re-closed by ray-ray intersection, so no gaps
    /// are introduced. Walls are never modified.
    /// </summary>
    public class AlignSketchToWallsCommand : ExternalEventCommandBase
    {
        private SketchAlignmentEventHandler _handler
        {
            get { return (SketchAlignmentEventHandler)Handler; }
        }

        public override string CommandName
        {
            get { return "align_sketch_to_walls"; }
        }

        public AlignSketchToWallsCommand(UIApplication uiApp)
            : base(new SketchAlignmentEventHandler(), uiApp)
        {
        }

        public override object Execute(JObject parameters, string requestId)
        {
            try
            {
                _handler.TargetHosts = ParseIntSet(parameters, "hostIds");
                _handler.TargetWalls = ParseIntSet(parameters, "wallIds");
                _handler.Categories = ParseStringSet(parameters, "categories");

                if (parameters?["toleranceInches"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["toleranceInches"].ToString(), out value) || value <= 0.0)
                        throw new Exception("toleranceInches must be a positive number");
                    _handler.ToleranceInches = value;
                }

                if (parameters?["maxAngleDeg"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["maxAngleDeg"].ToString(), out value) || value <= 0.0 || value > 45.0)
                        throw new Exception("maxAngleDeg must be greater than 0 and at most 45");
                    _handler.MaxAngleDeg = value;
                }

                if (parameters?["minOverlapInches"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["minOverlapInches"].ToString(), out value) || value < 0.0)
                        throw new Exception("minOverlapInches must be zero or greater");
                    _handler.MinOverlapInches = value;
                }

                if (parameters?["maxMoveInches"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["maxMoveInches"].ToString(), out value) || value <= 0.0)
                        throw new Exception("maxMoveInches must be a positive number");
                    _handler.MaxMoveInches = value;
                }

                if (parameters?["maxElements"] != null)
                {
                    int value;
                    if (!int.TryParse(parameters["maxElements"].ToString(), out value) || value <= 0)
                        throw new Exception("maxElements must be a positive integer");
                    _handler.MaxElementsPerRun = value;
                }

                if (parameters?["previewOnly"] != null)
                {
                    bool value;
                    if (bool.TryParse(parameters["previewOnly"].ToString(), out value))
                        _handler.PreviewOnly = value;
                }

                if (parameters?["includeNearMisses"] != null)
                {
                    bool value;
                    if (bool.TryParse(parameters["includeNearMisses"].ToString(), out value))
                        _handler.IncludeNearMisses = value;
                }

                if (parameters?["includeWallEnds"] != null)
                {
                    bool value;
                    if (bool.TryParse(parameters["includeWallEnds"].ToString(), out value))
                        _handler.IncludeWallEnds = value;
                }

                if (parameters?["endToleranceInches"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["endToleranceInches"].ToString(), out value) || value <= 0.0)
                        throw new Exception("endToleranceInches must be a positive number");
                    _handler.EndToleranceInches = value;
                }

                if (parameters?["alreadyAlignedInches"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["alreadyAlignedInches"].ToString(), out value) || value < 0.0)
                        throw new Exception("alreadyAlignedInches must be zero or greater");
                    _handler.AlreadyAlignedInches = value;
                }
                else
                {
                    _handler.AlreadyAlignedInches = 0.01;
                }

                if (parameters?["ambiguityInches"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["ambiguityInches"].ToString(), out value) || value < 0.0)
                        throw new Exception("ambiguityInches must be zero or greater");
                    _handler.AmbiguityInches = value;
                }
                else
                {
                    _handler.AmbiguityInches = 0.01;
                }

                if (parameters?["minSegmentInches"] != null)
                {
                    double value;
                    if (!double.TryParse(parameters["minSegmentInches"].ToString(), out value) || value <= 0.0)
                        throw new Exception("minSegmentInches must be a positive number");
                    _handler.MinSegmentInches = value;
                }
                else
                {
                    _handler.MinSegmentInches = 0.0625;
                }

                if (RaiseAndWaitForCompletion(60000))
                {
                    return _handler.Result;
                }

                throw new TimeoutException("align_sketch_to_walls operation timed out");
            }
            catch (Exception ex)
            {
                throw new Exception("Failed to align sketch to walls: " + ex.Message, ex);
            }
        }

        private static HashSet<int> ParseIntSet(JObject parameters, string name)
        {
            var result = new HashSet<int>();
            JToken token = parameters?[name];
            if (token == null) return result;

            if (token is JArray array)
            {
                foreach (JToken item in array)
                {
                    int value;
                    if (int.TryParse(item.ToString(), out value)) result.Add(value);
                }
                return result;
            }

            string text = token.ToString();
            string[] parts = text.Split(new[] { ',', ';', ' ', '\t', '[', ']' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                int value;
                if (int.TryParse(part, out value)) result.Add(value);
            }
            return result;
        }

        private static HashSet<string> ParseStringSet(JObject parameters, string name)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            JToken token = parameters?[name];
            if (token == null) return result;

            if (token is JArray array)
            {
                foreach (JToken item in array)
                {
                    string value = item.ToString().Trim();
                    if (value.Length > 0) result.Add(value);
                }
                return result;
            }

            string text = token.ToString();
            string[] parts = text.Split(new[] { ',', ';', ' ', '\t', '[', ']' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts) result.Add(part);
            return result;
        }
    }
}
