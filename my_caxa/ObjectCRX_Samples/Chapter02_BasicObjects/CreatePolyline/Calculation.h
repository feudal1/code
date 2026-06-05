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
	static double CCalculation::PI();
	static double CCalculation::Max(double a, double b);
	static double CCalculation::Min(double a, double b);
	// 弧度转化为角度
	static double CCalculation::RtoG(double angle);
	// 角度转化为弧度
	static double CCalculation::GtoR(double angle);
};

