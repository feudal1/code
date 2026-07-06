// LineClusterObb.cpp - port of dal_cluster_obb.py cluster_lines + OBB drawing

#include "stdafx.h"
#include "MyCaxaCommands.h"
#include "MyCaxaSelection.h"
#include "crxutcds.h"
#include "crxedcds.h"
#include "cdscodes.h"
#include "crxdb.h"
#include "dbapserv.h"
#include "dbents.h"
#include "dbpl.h"
#include "dbsymtb.h"
#include <algorithm>
#include <cmath>
#include <set>
#include <vector>

#ifndef M_PI
#define M_PI 3.14159265358979323846
#endif

static const TCHAR* kObbClusterLayerName = _T("obb_clusters");
static const double kClusterDistanceFraction = 0.05;
static const double kMinClusterDistance = 1.0;

static const int kClusterColors[] = {
	1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20
};
static const int kClusterColorCount = (int)(sizeof(kClusterColors) / sizeof(kClusterColors[0]));

static int PromptUserSelection(const TCHAR* prompt, crx_name ss)
{
	int rt = crxedSSGet(NULL, NULL, NULL, NULL, ss);
	if (rt != RTNORM)
		rt = crxedSSGet(_T("_I"), NULL, NULL, NULL, ss);
	if (rt != RTNORM && prompt)
		rt = crxedSSGet(prompt, NULL, NULL, NULL, ss);
	return rt;
}

struct LineSeg2d
{
	double x0, y0, x1, y1;
};

struct LineClusterRec
{
	std::vector<LineSeg2d> lines;
	double min_x, max_x, min_y, max_y;
};

struct Pt2d
{
	double x, y;
};

struct OrientedBBox
{
	Pt2d corners[4];
	double width;
	double height;
	double area;
	double angleDeg;
	Pt2d center;
	bool valid;
};

static void UpdateBoundsFromLine(
	const LineSeg2d& line,
	double& minX, double& maxX, double& minY, double& maxY)
{
	minX = (std::min)(minX, (std::min)(line.x0, line.x1));
	maxX = (std::max)(maxX, (std::max)(line.x0, line.x1));
	minY = (std::min)(minY, (std::min)(line.y0, line.y1));
	maxY = (std::max)(maxY, (std::max)(line.y0, line.y1));
}

static void AppendCircleSegments(
	const CRxGePoint3d& center,
	double radius,
	int segments,
	std::vector<LineSeg2d>& outLines)
{
	if (radius < 1e-9 || segments < 3)
		return;

	std::vector<Pt2d> pts;
	pts.reserve((size_t)segments);
	for (int k = 0; k < segments; ++k)
	{
		const double ang = 2.0 * M_PI * k / segments;
		Pt2d p;
		p.x = center.x + radius * cos(ang);
		p.y = center.y + radius * sin(ang);
		pts.push_back(p);
	}

	for (int k = 0; k < segments; ++k)
	{
		const Pt2d& a = pts[(size_t)k];
		const Pt2d& b = pts[(size_t)((k + 1) % segments)];
		LineSeg2d seg = { a.x, a.y, b.x, b.y };
		outLines.push_back(seg);
	}
}

static void AppendArcSegments(
	const CRxGePoint3d& center,
	double radius,
	double startAngle,
	double endAngle,
	int segments,
	std::vector<LineSeg2d>& outLines)
{
	if (radius < 1e-9 || segments < 2)
		return;

	double sa = startAngle;
	double ea = endAngle;
	if (ea < sa)
		ea += 2.0 * M_PI;

	std::vector<Pt2d> pts;
	pts.reserve((size_t)segments);
	for (int k = 0; k < segments; ++k)
	{
		const double ang = sa + (ea - sa) * k / (segments - 1);
		Pt2d p;
		p.x = center.x + radius * cos(ang);
		p.y = center.y + radius * sin(ang);
		pts.push_back(p);
	}

	for (int k = 0; k < segments - 1; ++k)
	{
		LineSeg2d seg = {
			pts[(size_t)k].x, pts[(size_t)k].y,
			pts[(size_t)k + 1].x, pts[(size_t)k + 1].y
		};
		outLines.push_back(seg);
	}
}

static void AppendCircArc2dSegments(
	const CRxGeCircArc2d& arc,
	int segments,
	std::vector<LineSeg2d>& outLines)
{
	const CRxGePoint2d center = arc.center();
	const double radius = arc.radius();
	double sa = arc.startAng();
	double ea = arc.endAng();
	if (ea < sa)
		ea += 2.0 * M_PI;

	std::vector<Pt2d> pts;
	pts.reserve((size_t)segments);
	for (int k = 0; k < segments; ++k)
	{
		const double ang = sa + (ea - sa) * k / (segments - 1);
		Pt2d p;
		p.x = center.x + radius * cos(ang);
		p.y = center.y + radius * sin(ang);
		pts.push_back(p);
	}

	for (int k = 0; k < segments - 1; ++k)
	{
		LineSeg2d seg = {
			pts[(size_t)k].x, pts[(size_t)k].y,
			pts[(size_t)k + 1].x, pts[(size_t)k + 1].y
		};
		outLines.push_back(seg);
	}
}

static void AppendPolylineSegments(
	CRxDbPolyline* pPoly,
	std::vector<LineSeg2d>& outLines)
{
	const unsigned int nVerts = pPoly->numVerts();
	if (nVerts < 2)
		return;

	const unsigned int nSegs = pPoly->isClosed() ? nVerts : (nVerts - 1);
	for (unsigned int i = 0; i < nSegs; ++i)
	{
		const unsigned int j = (i + 1) % nVerts;
		double bulge = 0.0;
		pPoly->getBulgeAt(i, bulge);

		if (fabs(bulge) > 1e-9)
		{
			CRxGeCircArc2d arc;
			if (pPoly->getArcSegAt(i, arc) == CDraft::eOk)
				AppendCircArc2dSegments(arc, 24, outLines);
			continue;
		}

		CRxGePoint2d pt0, pt1;
		if (pPoly->getPointAt(i, pt0) != CDraft::eOk ||
			pPoly->getPointAt(j, pt1) != CDraft::eOk)
			continue;

		outLines.push_back({ pt0.x, pt0.y, pt1.x, pt1.y });
	}
}

static void ComputeLinesBounds(
	const std::vector<LineSeg2d>& lines,
	double& minX,
	double& maxX,
	double& minY,
	double& maxY)
{
	minX = maxX = lines[0].x0;
	minY = maxY = lines[0].y0;
	for (size_t i = 0; i < lines.size(); ++i)
		UpdateBoundsFromLine(lines[i], minX, maxX, minY, maxY);
}

static double ComputeClusterDistanceThreshold(const std::vector<LineSeg2d>& lines)
{
	if (lines.empty())
		return kMinClusterDistance;

	double minX = 0.0, maxX = 0.0, minY = 0.0, maxY = 0.0;
	ComputeLinesBounds(lines, minX, maxX, minY, maxY);

	const double spanX = maxX - minX;
	const double spanY = maxY - minY;
	const double fullLength = (std::max)(spanX, spanY);
	const double threshold = fullLength * kClusterDistanceFraction;
	return (threshold < kMinClusterDistance) ? kMinClusterDistance : threshold;
}

static std::vector<LineSeg2d> ExtractLinesFromEntity(CRxDbEntity* pEnt)
{
	std::vector<LineSeg2d> lines;
	if (!pEnt)
		return lines;

	if (CRxDbLine* pLine = CRxDbLine::cast(pEnt))
	{
		const CRxGePoint3d s = pLine->startPoint();
		const CRxGePoint3d e = pLine->endPoint();
		lines.push_back({ s.x, s.y, e.x, e.y });
		return lines;
	}

	if (CRxDbCircle* pCircle = CRxDbCircle::cast(pEnt))
	{
		AppendCircleSegments(pCircle->center(), pCircle->radius(), 80, lines);
		return lines;
	}

	if (CRxDbArc* pArc = CRxDbArc::cast(pEnt))
	{
		AppendArcSegments(
			pArc->center(),
			pArc->radius(),
			pArc->startAngle(),
			pArc->endAngle(),
			40,
			lines);
		return lines;
	}

	if (CRxDbPolyline* pPoly = CRxDbPolyline::cast(pEnt))
	{
		AppendPolylineSegments(pPoly, lines);
		return lines;
	}

	return lines;
}

static std::vector<LineClusterRec> ClusterLines(
	const std::vector<LineSeg2d>& lines,
	double distanceThreshold)
{
	std::vector<LineClusterRec> clusters;
	if (lines.empty())
		return clusters;

	std::vector<LineSeg2d> remaining = lines;

	while (!remaining.empty())
	{
		const LineSeg2d seed = remaining.front();
		remaining.erase(remaining.begin());

		std::vector<LineSeg2d> currentCluster;
		currentCluster.push_back(seed);

		double minX = (std::min)(seed.x0, seed.x1);
		double maxX = (std::max)(seed.x0, seed.x1);
		double minY = (std::min)(seed.y0, seed.y1);
		double maxY = (std::max)(seed.y0, seed.y1);

		for (;;)
		{
			const double expandedMinX = minX - distanceThreshold;
			const double expandedMaxX = maxX + distanceThreshold;
			const double expandedMinY = minY - distanceThreshold;
			const double expandedMaxY = maxY + distanceThreshold;

			std::vector<size_t> toAddIdx;
			for (size_t i = 0; i < remaining.size(); ++i)
			{
				const LineSeg2d& line = remaining[i];
				bool inCluster = false;
				if (line.x0 >= expandedMinX && line.x0 <= expandedMaxX &&
					line.y0 >= expandedMinY && line.y0 <= expandedMaxY)
					inCluster = true;
				else if (line.x1 >= expandedMinX && line.x1 <= expandedMaxX &&
					line.y1 >= expandedMinY && line.y1 <= expandedMaxY)
					inCluster = true;
				if (inCluster)
					toAddIdx.push_back(i);
			}

			if (toAddIdx.empty())
				break;

			for (size_t k = 0; k < toAddIdx.size(); ++k)
			{
				const LineSeg2d& line = remaining[toAddIdx[k]];
				currentCluster.push_back(line);
				UpdateBoundsFromLine(line, minX, maxX, minY, maxY);
			}

			std::sort(toAddIdx.begin(), toAddIdx.end(), std::greater<size_t>());
			for (size_t k = 0; k < toAddIdx.size(); ++k)
				remaining.erase(remaining.begin() + (ptrdiff_t)toAddIdx[k]);
		}

		for (size_t ci = 0; ci < clusters.size(); )
		{
			LineClusterRec& cluster = clusters[ci];
			if (minX <= cluster.min_x && minY <= cluster.min_y &&
				maxX >= cluster.max_x && maxY >= cluster.max_y)
			{
				currentCluster.insert(
					currentCluster.end(),
					cluster.lines.begin(),
					cluster.lines.end());
				clusters.erase(clusters.begin() + (ptrdiff_t)ci);
			}
			else
			{
				++ci;
			}
		}

		LineClusterRec rec;
		rec.lines = currentCluster;
		rec.min_x = minX;
		rec.max_x = maxX;
		rec.min_y = minY;
		rec.max_y = maxY;
		clusters.push_back(rec);
	}

	return clusters;
}

static void GetPointsFromCluster(const LineClusterRec& cluster, std::vector<Pt2d>& outPoints)
{
	struct PtLess
	{
		bool operator()(const Pt2d& a, const Pt2d& b) const
		{
			if (a.x != b.x) return a.x < b.x;
			return a.y < b.y;
		}
	};

	std::set<Pt2d, PtLess> uniq;
	for (size_t i = 0; i < cluster.lines.size(); ++i)
	{
		const LineSeg2d& ln = cluster.lines[i];
		Pt2d p0 = { ln.x0, ln.y0 };
		Pt2d p1 = { ln.x1, ln.y1 };
		uniq.insert(p0);
		uniq.insert(p1);
	}

	outPoints.clear();
	outPoints.reserve(uniq.size());
	for (std::set<Pt2d, PtLess>::const_iterator it = uniq.begin(); it != uniq.end(); ++it)
		outPoints.push_back(*it);
}

static Pt2d RotatePoint(const Pt2d& p, double angleDeg, const Pt2d& center)
{
	double x = p.x - center.x;
	double y = p.y - center.y;
	const double rad = angleDeg * M_PI / 180.0;
	const double c = cos(rad);
	const double s = sin(rad);
	Pt2d out;
	out.x = x * c - y * s + center.x;
	out.y = x * s + y * c + center.y;
	return out;
}

static void GetBoundingBoxArea(
	const std::vector<Pt2d>& points,
	double angleDeg,
	double& outArea,
	double& outMinX,
	double& outMaxX,
	double& outMinY,
	double& outMaxY)
{
	const Pt2d center = { 0.0, 0.0 };
	std::vector<Pt2d> rotated;
	rotated.reserve(points.size());
	for (size_t i = 0; i < points.size(); ++i)
		rotated.push_back(RotatePoint(points[i], -angleDeg, center));

	double minX = rotated[0].x, maxX = rotated[0].x;
	double minY = rotated[0].y, maxY = rotated[0].y;
	for (size_t i = 1; i < rotated.size(); ++i)
	{
		minX = (std::min)(minX, rotated[i].x);
		maxX = (std::max)(maxX, rotated[i].x);
		minY = (std::min)(minY, rotated[i].y);
		maxY = (std::max)(maxY, rotated[i].y);
	}

	const double width = maxX - minX;
	const double height = maxY - minY;
	outArea = width * height;
	outMinX = minX;
	outMaxX = maxX;
	outMinY = minY;
	outMaxY = maxY;
}

static void TernarySearchMinArea(
	const std::vector<Pt2d>& points,
	double left,
	double right,
	double eps,
	double& outAngle,
	double& outArea,
	double& outMinX,
	double& outMaxX,
	double& outMinY,
	double& outMaxY)
{
	while (right - left > eps)
	{
		const double mid1 = left + (right - left) / 3.0;
		const double mid2 = right - (right - left) / 3.0;
		double area1, minX1, maxX1, minY1, maxY1;
		double area2, minX2, maxX2, minY2, maxY2;
		GetBoundingBoxArea(points, mid1, area1, minX1, maxX1, minY1, maxY1);
		GetBoundingBoxArea(points, mid2, area2, minX2, maxX2, minY2, maxY2);
		if (area1 < area2)
			right = mid2;
		else
			left = mid1;
	}

	outAngle = (left + right) / 2.0;
	GetBoundingBoxArea(points, outAngle, outArea, outMinX, outMaxX, outMinY, outMaxY);
}

static bool GetOrientedBoundingBoxApprox(const std::vector<Pt2d>& points, OrientedBBox& outObb)
{
	outObb.valid = false;
	if (points.empty())
		return false;

	if (points.size() == 1)
	{
		const double size = 1.0;
		const double hx = size / 2.0;
		const double hy = size / 2.0;
		const double x = points[0].x;
		const double y = points[0].y;
		outObb.corners[0] = { x - hx, y - hy };
		outObb.corners[1] = { x + hx, y - hy };
		outObb.corners[2] = { x + hx, y + hy };
		outObb.corners[3] = { x - hx, y + hy };
		outObb.width = size;
		outObb.height = size;
		outObb.area = size * size;
		outObb.angleDeg = 0.0;
		outObb.center = { x, y };
		outObb.valid = true;
		return true;
	}

	std::vector<double> anglesToCheck;
	for (int deg = 0; deg < 180; deg += 2)
		anglesToCheck.push_back((double)deg);

	double maxDist = 0.0;
	Pt2d p1 = points[0], p2 = points[1];
	for (size_t i = 0; i < points.size(); ++i)
	{
		for (size_t j = i + 1; j < points.size(); ++j)
		{
			const double dx = points[i].x - points[j].x;
			const double dy = points[i].y - points[j].y;
			const double dist = sqrt(dx * dx + dy * dy);
			if (dist > maxDist)
			{
				maxDist = dist;
				p1 = points[i];
				p2 = points[j];
			}
		}
	}

	if (maxDist > 1e-9)
	{
		const double angle = atan2(p2.y - p1.y, p2.x - p1.x) * 180.0 / M_PI;
		anglesToCheck.push_back(fmod(angle + 360.0, 180.0));
		anglesToCheck.push_back(fmod(angle + 90.0 + 360.0, 180.0));
	}

	double minArea = 1e300;
	double bestAngle = 0.0;
	double bestMinX = 0, bestMaxX = 0, bestMinY = 0, bestMaxY = 0;

	for (size_t i = 0; i < anglesToCheck.size(); ++i)
	{
		double area, minX, maxX, minY, maxY;
		GetBoundingBoxArea(points, anglesToCheck[i], area, minX, maxX, minY, maxY);
		if (area < minArea)
		{
			minArea = area;
			bestAngle = anglesToCheck[i];
			bestMinX = minX;
			bestMaxX = maxX;
			bestMinY = minY;
			bestMaxY = maxY;
		}
	}

	const double searchRange = 5.0;
	double leftAngle = fmod(bestAngle - searchRange + 360.0, 180.0);
	double rightAngle = fmod(bestAngle + searchRange + 360.0, 180.0);

	double optimalAngle = bestAngle;
	double finalMinX = bestMinX, finalMaxX = bestMaxX;
	double finalMinY = bestMinY, finalMaxY = bestMaxY;

	if (leftAngle > rightAngle)
	{
		double area1, minX1, maxX1, minY1, maxY1;
		double area2, minX2, maxX2, minY2, maxY2;
		double ang1, ang2;
		TernarySearchMinArea(points, 0.0, rightAngle, 1e-6, ang1, area1, minX1, maxX1, minY1, maxY1);
		TernarySearchMinArea(points, leftAngle, 180.0, 1e-6, ang2, area2, minX2, maxX2, minY2, maxY2);
		if (area1 < area2)
		{
			optimalAngle = ang1;
			minArea = area1;
			finalMinX = minX1; finalMaxX = maxX1; finalMinY = minY1; finalMaxY = maxY1;
		}
		else
		{
			optimalAngle = ang2;
			minArea = area2;
			finalMinX = minX2; finalMaxX = maxX2; finalMinY = minY2; finalMaxY = maxY2;
		}
	}
	else
	{
		TernarySearchMinArea(
			points, leftAngle, rightAngle, 1e-6,
			optimalAngle, minArea, finalMinX, finalMaxX, finalMinY, finalMaxY);
	}

	const Pt2d rotCorners[4] = {
		{ finalMinX, finalMinY },
		{ finalMaxX, finalMinY },
		{ finalMaxX, finalMaxY },
		{ finalMinX, finalMaxY }
	};
	const Pt2d centerRot = {
		(finalMinX + finalMaxX) / 2.0,
		(finalMinY + finalMaxY) / 2.0
	};
	const Pt2d origin = { 0.0, 0.0 };
	for (int i = 0; i < 4; ++i)
		outObb.corners[i] = RotatePoint(rotCorners[i], optimalAngle, origin);
	outObb.center = RotatePoint(centerRot, optimalAngle, origin);
	outObb.width = finalMaxX - finalMinX;
	outObb.height = finalMaxY - finalMinY;
	outObb.area = minArea;
	outObb.angleDeg = optimalAngle;
	outObb.valid = true;
	return true;
}

static CRxDbDatabase* GetWorkingDatabaseSafe()
{
	CRxDbHostApplicationServices* host = crxdbHostApplicationServices();
	if (!host)
		return nullptr;
	return host->workingDatabase();
}

static bool ResolveObbClusterLayerId(CRxDbObjectId& layerId)
{
	CRxDbDatabase* db = GetWorkingDatabaseSafe();
	if (!db)
		return false;

	CRxDbLayerTable* pLayerTbl = nullptr;
	if (db->getLayerTable(pLayerTbl, CRxDb::kForRead) != CDraft::eOk)
		return false;

	if (pLayerTbl->has(kObbClusterLayerName))
	{
		pLayerTbl->getAt(kObbClusterLayerName, layerId);
		pLayerTbl->close();
		return true;
	}
	pLayerTbl->close();

	if (db->getLayerTable(pLayerTbl, CRxDb::kForWrite) != CDraft::eOk)
		return false;

	CRxDbLayerTableRecord* pLayerRec = new CRxDbLayerTableRecord();
	pLayerRec->setName(kObbClusterLayerName);
	if (pLayerTbl->add(layerId, pLayerRec) != CDraft::eOk)
	{
		delete pLayerRec;
		pLayerTbl->close();
		return false;
	}
	pLayerRec->close();
	pLayerTbl->close();
	return true;
}

static bool AppendEntityToModelSpace(CRxDbEntity* pEnt)
{
	CRxDbDatabase* db = GetWorkingDatabaseSafe();
	if (!db)
	{
		delete pEnt;
		return false;
	}

	CRxDbBlockTable* pBlockTable = nullptr;
	if (db->getSymbolTable(pBlockTable, CRxDb::kForRead) != CDraft::eOk)
	{
		delete pEnt;
		return false;
	}

	CRxDbBlockTableRecord* pSpace = nullptr;
	if (pBlockTable->getAt(CRXDB_MODEL_SPACE, pSpace, CRxDb::kForWrite) != CDraft::eOk)
	{
		pBlockTable->close();
		delete pEnt;
		return false;
	}

	CRxDbObjectId newId;
	pSpace->appendAcDbEntity(newId, pEnt);
	pSpace->close();
	pBlockTable->close();
	pEnt->close();
	return true;
}

static bool AppendObbLine(
	const CRxGePoint3d& ptStart,
	const CRxGePoint3d& ptEnd,
	const CRxDbObjectId& layerId,
	int colorIndex)
{
	if (ptStart.distanceTo(ptEnd) < 1e-6)
		return false;

	CRxDbLine* pLine = new CRxDbLine(ptStart, ptEnd);
	pLine->setLayer(layerId);
	pLine->setColorIndex(colorIndex);
	return AppendEntityToModelSpace(pLine);
}

static bool AppendObbText(
	const CRxGePoint3d& position,
	const TCHAR* text,
	double height,
	const CRxDbObjectId& layerId,
	int colorIndex)
{
	CRxDbText* pText = new CRxDbText(position, text, CRxDbObjectId::kNull, height, 0.0);
	pText->setLayer(layerId);
	pText->setColorIndex(colorIndex);
	return AppendEntityToModelSpace(pText);
}

static void DrawBoundingBoxWithText(
	const OrientedBBox& obb,
	int colorIndex,
	int clusterId,
	const CRxDbObjectId& layerId)
{
	if (!obb.valid)
		return;

	for (int i = 0; i < 4; ++i)
	{
		const int j = (i + 1) % 4;
		AppendObbLine(
			CRxGePoint3d(obb.corners[i].x, obb.corners[i].y, 0.0),
			CRxGePoint3d(obb.corners[j].x, obb.corners[j].y, 0.0),
			layerId,
			colorIndex);
	}

	double centerX = 0.0, centerY = 0.0;
	for (int i = 0; i < 4; ++i)
	{
		centerX += obb.corners[i].x;
		centerY += obb.corners[i].y;
	}
	centerX /= 4.0;
	centerY /= 4.0;

	CString idText;
	idText.Format(_T("%d"), clusterId);
	const double idHeight = 5.0;
	AppendObbText(
		CRxGePoint3d(centerX, centerY, 0.0),
		idText,
		idHeight,
		layerId,
		colorIndex);

	double topRightScore = -1e300;
	Pt2d topRight = obb.corners[0];
	for (int i = 0; i < 4; ++i)
	{
		const double score = obb.corners[i].x + obb.corners[i].y;
		if (score > topRightScore)
		{
			topRightScore = score;
			topRight = obb.corners[i];
		}
	}

	CString dimText;
	dimText.Format(_T("%.0f*%.0f"), obb.width, obb.height);
	const double dimHeight = (std::max)(obb.width, obb.height) * 0.05;
	const double dimTextHeight = (dimHeight < 5.0) ? 5.0 : dimHeight;
	AppendObbText(
		CRxGePoint3d(topRight.x + 5.0, topRight.y + 5.0, 0.0),
		dimText,
		dimTextHeight,
		layerId,
		colorIndex);
}

static int ProcessClustersAndDraw(
	const std::vector<LineClusterRec>& clusters,
	const CRxDbObjectId& layerId,
	double /*distanceThreshold*/)
{
	int drawn = 0;
	for (size_t i = 0; i < clusters.size(); ++i)
	{
		std::vector<Pt2d> points;
		GetPointsFromCluster(clusters[i], points);

		OrientedBBox obb;
		if (!GetOrientedBoundingBoxApprox(points, obb))
			continue;

		const int colorIndex = kClusterColors[i % kClusterColorCount];
		DrawBoundingBoxWithText(obb, colorIndex, (int)i, layerId);
		++drawn;
	}
	return drawn;
}

void CmdClusterObb()
{
	MyCaxaMarkCommandEntered();
	MyCaxaBridgeTrace(_T("CmdClusterObb 已进入 thread=%u"), GetCurrentThreadId());

	if (!GetWorkingDatabaseSafe())
	{
		MyCaxaCmdMsg(_T("\n当前无可用图纸数据库，请先打开或激活一张图纸。"));
		return;
	}

	CRxDbObjectId layerId;
	if (!ResolveObbClusterLayerId(layerId))
	{
		MyCaxaCmdMsg(_T("\n无法获取或创建图层 [%s]。"), kObbClusterLayerName);
		return;
	}

	crx_name ss;
	const int rt = MyCaxaHasBridgeSelectionHandles()
		? MyCaxaAcquireUserSelection(_T("\n选择直线/多段线/圆/圆弧: "), ss)
		: PromptUserSelection(_T("\n选择直线/多段线/圆/圆弧: "), ss);

	if (rt != RTNORM)
	{
		MyCaxaCmdMsg(_T("\n未选择对象。"));
		return;
	}

	long length = 0;
	crxedSSLength(ss, &length);

	std::vector<LineSeg2d> allLines;
	allLines.reserve((size_t)length * 4);

	for (long i = 0; i < length; ++i)
	{
		crx_name ent;
		crxedSSName(ss, i, ent);

		CRxDbObjectId objId;
		if (crxdbGetObjectId(objId, ent) != CDraft::eOk)
			continue;

		CRxDbEntity* pEnt = nullptr;
		if (crxdbOpenCRxDbEntity(pEnt, objId, CRxDb::kForRead) != CDraft::eOk)
			continue;

		const std::vector<LineSeg2d> segs = ExtractLinesFromEntity(pEnt);
		allLines.insert(allLines.end(), segs.begin(), segs.end());
		pEnt->close();
	}

	crxedSSFree(ss);

	if (allLines.empty())
	{
		MyCaxaCmdMsg(_T("\n未从选中对象提取到线段（支持直线、多段线、圆、圆弧）。"));
		return;
	}

	const double clusterDistance = ComputeClusterDistanceThreshold(allLines);
	const std::vector<LineClusterRec> clusters =
		ClusterLines(allLines, clusterDistance);

	if (clusters.empty())
	{
		MyCaxaCmdMsg(_T("\n聚类结果为空。"));
		return;
	}

	const int drawn = ProcessClustersAndDraw(clusters, layerId, clusterDistance);

	MyCaxaCmdMsg(
		_T("\n聚类完成：共 %d 个簇，已在图层 [%s] 绘制 %d 个 OBB 框（距离阈值 %.1f，选区全长 5%%）。"),
		(int)clusters.size(),
		kObbClusterLayerName,
		drawn,
		clusterDistance);
}

static const TCHAR* kEntityObbLayerName = _T("entity_obb");

static bool ResolveEntityObbLayerId(CRxDbObjectId& layerId)
{
	CRxDbDatabase* db = GetWorkingDatabaseSafe();
	if (!db)
		return false;

	CRxDbLayerTable* pLayerTbl = nullptr;
	if (db->getLayerTable(pLayerTbl, CRxDb::kForRead) != CDraft::eOk)
		return false;

	if (pLayerTbl->has(kEntityObbLayerName))
	{
		pLayerTbl->getAt(kEntityObbLayerName, layerId);
		pLayerTbl->close();
		return true;
	}
	pLayerTbl->close();

	if (db->getLayerTable(pLayerTbl, CRxDb::kForWrite) != CDraft::eOk)
		return false;

	CRxDbLayerTableRecord* pLayerRec = new CRxDbLayerTableRecord();
	pLayerRec->setName(kEntityObbLayerName);
	if (pLayerTbl->add(layerId, pLayerRec) != CDraft::eOk)
	{
		delete pLayerRec;
		pLayerTbl->close();
		return false;
	}
	pLayerRec->close();
	pLayerTbl->close();
	return true;
}

static void DrawEntityObbWithDimensions(
	const OrientedBBox& obb,
	const CRxDbObjectId& layerId,
	int entityIndex)
{
	if (!obb.valid)
		return;

	const int colorIndex = 2; // 黄色

	for (int i = 0; i < 4; ++i)
	{
		const int j = (i + 1) % 4;
		AppendObbLine(
			CRxGePoint3d(obb.corners[i].x, obb.corners[i].y, 0.0),
			CRxGePoint3d(obb.corners[j].x, obb.corners[j].y, 0.0),
			layerId,
			colorIndex);
	}

	CString dimText;
	dimText.Format(_T("%.2f x %.2f"), obb.width, obb.height);
	const double dimHeight = (std::max)(obb.width, obb.height) * 0.08;
	const double dimTextHeight = (dimHeight < 3.0) ? 3.0 : dimHeight;

	double topRightScore = -1e300;
	Pt2d topRight = obb.corners[0];
	for (int i = 0; i < 4; ++i)
	{
		const double score = obb.corners[i].x + obb.corners[i].y;
		if (score > topRightScore)
		{
			topRightScore = score;
			topRight = obb.corners[i];
		}
	}

	AppendObbText(
		CRxGePoint3d(topRight.x + 2.0, topRight.y + 2.0, 0.0),
		dimText,
		dimTextHeight,
		layerId,
		colorIndex);

	CString indexText;
	indexText.Format(_T("#%d"), entityIndex);
	AppendObbText(
		CRxGePoint3d(obb.center.x, obb.center.y, 0.0),
		indexText,
		dimTextHeight * 0.8,
		layerId,
		colorIndex);
}

void CmdEntityObb()
{
	MyCaxaMarkCommandEntered();
	MyCaxaBridgeTrace(_T("CmdEntityObb 已进入 thread=%u"), GetCurrentThreadId());

	if (!GetWorkingDatabaseSafe())
	{
		MyCaxaCmdMsg(_T("\n当前无可用图纸数据库，请先打开或激活一张图纸。"));
		return;
	}

	CRxDbObjectId layerId;
	if (!ResolveEntityObbLayerId(layerId))
	{
		MyCaxaCmdMsg(_T("\n无法获取或创建图层 [%s]。"), kEntityObbLayerName);
		return;
	}

	crx_name ss;
	const int rt = MyCaxaHasBridgeSelectionHandles()
		? MyCaxaAcquireUserSelection(_T("\n选择要标注OBB边界的实体: "), ss)
		: PromptUserSelection(_T("\n选择要标注OBB边界的实体: "), ss);

	if (rt != RTNORM)
	{
		MyCaxaCmdMsg(_T("\n未选择对象。"));
		return;
	}

	long length = 0;
	crxedSSLength(ss, &length);

	int processedCount = 0;
	int successCount = 0;

	for (long i = 0; i < length; ++i)
	{
		crx_name ent;
		crxedSSName(ss, i, ent);

		CRxDbObjectId objId;
		if (crxdbGetObjectId(objId, ent) != CDraft::eOk)
			continue;

		CRxDbEntity* pEnt = nullptr;
		if (crxdbOpenCRxDbEntity(pEnt, objId, CRxDb::kForRead) != CDraft::eOk)
			continue;

		++processedCount;

		const std::vector<LineSeg2d> segs = ExtractLinesFromEntity(pEnt);
		pEnt->close();

		if (segs.empty())
			continue;

		std::vector<Pt2d> points;
		for (size_t j = 0; j < segs.size(); ++j)
		{
			Pt2d p0 = { segs[j].x0, segs[j].y0 };
			Pt2d p1 = { segs[j].x1, segs[j].y1 };
			points.push_back(p0);
			points.push_back(p1);
		}

		OrientedBBox obb;
		if (GetOrientedBoundingBoxApprox(points, obb))
		{
			DrawEntityObbWithDimensions(obb, layerId, processedCount);
			++successCount;
		}
	}

	crxedSSFree(ss);

	MyCaxaCmdMsg(
		_T("\n实体OBB标注完成：共处理 %d 个实体，成功标注 %d 个（已在图层 [%s]）。"),
		processedCount,
		successCount,
		kEntityObbLayerName);
}
