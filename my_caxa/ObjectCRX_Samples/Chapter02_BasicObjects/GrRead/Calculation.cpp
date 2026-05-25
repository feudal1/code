#include "StdAfx.h"
#include "Calculation.h"
#include "geassign.h"
#include "crxutcds.h"


CCalculation::CCalculation(void)
{
}


CCalculation::~CCalculation(void)
{
}

CRxGePoint3d CCalculation::PolarPoint(const CRxGePoint3d& pt, double angle,
	double distance)
{
	ads_point ptForm, ptTo;
	ptForm[X] = pt.x;
	ptForm[Y] = pt.y;
	ptForm[Z] = pt.z;
	acutPolar(ptForm, angle, distance, ptTo);
	return asPnt3d(ptTo);
}

double CCalculation::PI()
{
	return 4 * atan(1.0);
}

CRxGePoint3d CCalculation::RelativePoint(const CRxGePoint3d& pt,
	double x, double y)
{
	CRxGePoint3d ptReturn(pt.x + x, pt.y + y, pt.z);
	return ptReturn;
}