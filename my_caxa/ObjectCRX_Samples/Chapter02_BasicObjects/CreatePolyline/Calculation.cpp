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

double CCalculation::PI()
{
	return 4 * atan(1.0);
}
double CCalculation::Max(double a, double b)
{
	if (a > b)
	{
		return a;
	}
	else
	{
		return b;
	}
}
double CCalculation::Min(double a, double b)
{
	if (a < b)
	{
		return a;
	}
	else
	{
		return b;
	}
}

// 弧度转化为角度
double CCalculation::RtoG(double angle)
{
	return angle * 180 / CCalculation::PI();
}
// 角度转化为弧度
double CCalculation::GtoR(double angle)
{
	return angle * CCalculation::PI() / 180;
}