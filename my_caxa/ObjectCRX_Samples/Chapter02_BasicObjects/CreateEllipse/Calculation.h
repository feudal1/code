#pragma once
#include "gepnt2d.h"
#include "gepnt3d.h"
class CCalculation
{
public:
	CCalculation(void);
	~CCalculation(void);
public:
	static CRxGePoint3d CCalculation::Pt2dTo3d(CRxGePoint2d pt);
	static CRxGePoint2d CCalculation::MiddlePoint(CRxGePoint2d pt1, CRxGePoint2d pt2);
	static CRxGePoint3d CCalculation::MiddlePoint(CRxGePoint3d pt1, CRxGePoint3d pt2);
};

