using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game;
using Game.Net;
using Game.Rendering;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Color = UnityEngine.Color;

namespace AutoTramLines
{
    public partial class PlanTramOverlaySystem : GameSystemBase
    {
        private OverlayRenderSystem _overlayRenderSystem;
        private TramLineGenerator _generator;

        protected override void OnUpdate()
        {
            bool panelOpen = AutoTramLinesUISystem.Instance != null && AutoTramLinesUISystem.Instance.IsPanelVisible;
            int hoveredRouteId = AutoTramLinesUISystem.HoveredRouteId;
            int hoveredDiagIdx = AutoTramLinesUISystem.HoveredDiagnosticIndex;
            bool showDiags = panelOpen && (Mod.setting == null || Mod.setting.HighlightDiagnostics);

            if (hoveredRouteId <= 0 && !showDiags)
                return;

            _overlayRenderSystem ??= World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            _generator ??= World.GetOrCreateSystemManaged<TramLineGenerator>();
            if (_overlayRenderSystem == null || _generator == null)
                return;

            PlannedRoute hoveredRoute = null;
            if (hoveredRouteId > 0)
            {
                for (int r = 0; r < _generator.PlannedRoutes.Count; r++)
                {
                    if (_generator.PlannedRoutes[r].RouteId == hoveredRouteId)
                    {
                        hoveredRoute = _generator.PlannedRoutes[r];
                        break;
                    }
                }
            }

            var diagnostics = showDiags ? _generator.LatestDiagnostics?.Diagnostics : null;
            bool hasRouteToDraw = hoveredRoute != null && hoveredRoute.PathPoints != null && hoveredRoute.PathPoints.Count >= 2;
            bool hasDiagToDraw = diagnostics != null && diagnostics.Count > 0;

            if (!hasRouteToDraw && !hasDiagToDraw)
                return;

            var overlayBuffer = _overlayRenderSystem.GetBuffer(out JobHandle deps);
            deps.Complete();

            // 1. Draw Disconnected Islands & Double-Track Dead-End Stubs
            if (hasDiagToDraw)
            {
                for (int d = 0; d < diagnostics.Count; d++)
                {
                    var item = diagnostics[d];
                    bool isHoveredDiag = (d == hoveredDiagIdx);
                    bool isIsland = item.Kind == "DisconnectedIsland";

                    Color outlineCol = isHoveredDiag
                        ? new Color(1f, 0.94f, 0.25f, 1f)
                        : (isIsland ? new Color(0.92f, 0.22f, 0.22f, 0.95f) : new Color(0.96f, 0.62f, 0.12f, 0.95f));
                    Color fillCol = isIsland
                        ? new Color(0.92f, 0.22f, 0.22f, isHoveredDiag ? 0.32f : 0.18f)
                        : new Color(0.96f, 0.62f, 0.12f, isHoveredDiag ? 0.35f : 0.20f);

                    float radius = isIsland ? (isHoveredDiag ? 30f : 24f) : (isHoveredDiag ? 20f : 15f);
                    overlayBuffer.DrawCircle(
                        outlineCol,
                        fillCol,
                        isHoveredDiag ? 2.4f : 1.5f,
                        OverlayRenderSystem.StyleFlags.Projected,
                        default,
                        new float3(item.X, item.Y, item.Z),
                        radius);
                }
            }

            // 2. Draw Hovered Tram Route Path & Stop Markers
            if (hasRouteToDraw)
            {
                Color routeColor = new Color(
                    hoveredRoute.ColorR / 255f,
                    hoveredRoute.ColorG / 255f,
                    hoveredRoute.ColorB / 255f,
                    1f);
                Color outlineColor = new Color(0.06f, 0.08f, 0.12f, 0.9f);

                var pts = hoveredRoute.PathPoints;
                for (int i = 0; i + 1 < pts.Count; i++)
                {
                    float3 p0 = new float3(pts[i].x, pts[i].y, pts[i].z);
                    float3 p1 = new float3(pts[i + 1].x, pts[i + 1].y, pts[i + 1].z);
                    if (math.distancesq(p0, p1) < 0.04f)
                        continue;

                    Bezier4x3 segCurve = NetUtils.StraightCurve(p0, p1);
                    overlayBuffer.DrawCurve(
                        outlineColor,
                        routeColor,
                        0.75f,
                        OverlayRenderSystem.StyleFlags.Projected,
                        segCurve,
                        4.2f);
                }

                int hoveredStopIdx = AutoTramLinesUISystem.HoveredStopIndex;
                var stops = hoveredRoute.Stops;
                for (int s = 0; s < stops.Count; s++)
                {
                    var st = stops[s];
                    if (!st.Enabled)
                        continue;

                    bool isHighlighted = (hoveredStopIdx >= 0 && s == hoveredStopIdx);
                    float diameter = isHighlighted ? 11.0f : (s == 0 ? 8.8f : 7.0f);
                    Color fill = isHighlighted ? new Color(1f, 0.92f, 0.23f, 1f) : routeColor;
                    Color ring = isHighlighted
                        ? Color.white
                        : (st.PlacementKind == "Median" ? new Color(0.35f, 0.90f, 1f, 1f) : Color.white);

                    overlayBuffer.DrawCircle(
                        ring,
                        fill,
                        isHighlighted ? 1.8f : 1.1f,
                        OverlayRenderSystem.StyleFlags.Projected,
                        default,
                        st.Position,
                        diameter);
                }
            }

            _overlayRenderSystem.AddBufferWriter(default);
        }
    }
}
