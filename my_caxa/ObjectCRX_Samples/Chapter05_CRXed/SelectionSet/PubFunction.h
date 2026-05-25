#pragma once
class CPubFunction
{
public:
	CPubFunction(void);
	~CPubFunction(void);
//	bool PolyToGeCurve(const AcDbPolyline *& pPline, AcGeCurve2d *& pGeCurve);
	static bool PolyToGeCurve(const CRxDbPolyline *& pPline, CRxGeCurve2d *& pGeCurve);
	static bool SelectEntInPoly(CRxDbPolyline * pPline, CRxDbObjectIdArray & ObjectIdArray, const CxCHAR* selectMode, double approxEps);
	static struct resbuf* BuildRbFromPtArray(const CRxGePoint2dArray& arrPoints);
	static bool GetViewPortBound(CRxGePoint2d & ptMin, CRxGePoint2d & ptMax);
	static void ZoomExtents(void);
	static CRxDbViewTableRecord GetCurrentView(void);
	static CDraft::ErrorStatus WindowZoom(const CRxGePoint2d & ptMin, const CRxGePoint2d & ptMax, double scale);
};

