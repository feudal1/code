#include "StdAfx.h"
#include "Calculation.h"


CCalculation::CCalculation(void)
{
}


CCalculation::~CCalculation(void)
{
}


CRxGePoint3d CCalculation::Pt2dTo3d(CRxGePoint2d pt)
{
	CRxGePoint3d ptTemp(pt.x, pt.y, 0);
	return ptTemp;
}

CRxGePoint2d CCalculation::MiddlePoint(CRxGePoint2d pt1, CRxGePoint2d pt2)
{
	CRxGePoint2d pt;
	pt[X] = (pt1[X] + pt2[X]) / 2;
	pt[Y] = (pt1[Y] + pt2[Y]) / 2;
	return pt;
}

CRxGePoint3d CCalculation::MiddlePoint(CRxGePoint3d pt1, CRxGePoint3d pt2)
{
	CRxGePoint3d pt;
	pt[X] = (pt1[X] + pt2[X]) / 2;
	pt[Y] = (pt1[Y] + pt2[Y]) / 2;
	pt[Z] = (pt1[Z] + pt2[Z]) / 2;
	return pt;
}